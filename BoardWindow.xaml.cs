using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace StickyNoteIt;

/// <summary>
/// The corkboard. It draws the note list as uniform cards - it does not move the
/// real desktop windows around, so an explorer restart cannot disturb it.
///
/// Eight slots, four across and two down. The last one belongs to the storage bin,
/// leaving seven for notes, newest edit first. Past the seventh the rest cascade
/// off that slot the way a solitaire tableau does: the oldest at the back, the
/// newest in front, each step down and to the right.
///
/// The sideways step is what keeps the cascade usable. Stepping only downwards, a
/// card brought forward covers the 38 above it outright and whatever was there can
/// no longer be seen or clicked. Offset diagonally, every card keeps a corner of
/// its own that nothing in front of it can reach.
/// </summary>
public partial class BoardWindow : Window
{
    private const int Columns = 4;
    private const int Rows = 2;
    private const double CardWidth = 200;
    private const double CardHeight = 150;
    private const double Gap = 16;

    /// <summary>Slots 0-6 hold notes; slot 7 is the bin, bottom right.</summary>
    private const int NoteSlots = 7;
    private const int BinSlot = 7;

    /// <summary>
    /// How much of a buried card shows. Its own header is 16 and the first text
    /// line needs about 22 more, so this is what makes the peek worth reading.
    /// </summary>
    private const double PeekHeight = 38;

    /// <summary>
    /// Sideways step of the cascade. Kept small: it is what makes the stack read as
    /// a stack, and the cascade has only the gap beside its slot to grow into
    /// before it would run into the bin.
    /// </summary>
    private const double PeekWidth = 10;

    /// <summary>
    /// Cards drawn in the cascade, front one included; any more become a "+N" badge.
    /// Twelve notes is the ceiling and six slots fill before the cascade starts, so
    /// this only comes into play for a hand-edited notes.json.
    /// </summary>
    private const int PileDepth = 6;

    /// <summary>Speckled cork, built once and shared by every board.</summary>
    private static readonly Brush Cork = BuildCork();

    private static readonly Effect CardShadow = Frozen(new DropShadowEffect
    {
        BlurRadius = 7,
        ShadowDepth = 2.5,
        Direction = 270,
        Opacity = 0.35,
        Color = Colors.Black,
    });

    private readonly IReadOnlyList<Note> _notes;

    /// <summary>Every card on the board by note id, so a drop can find what it moved.</summary>
    private readonly Dictionary<string, Border> _cards = new();

    /// <summary>The cascade as it is currently stacked, back to front.</summary>
    private readonly List<(Note Note, Border Card)> _cascade = new();
    private Border? _moreBadge;
    private Point _cascadeAt;
    private DragGhost? _ghost;

    /// <summary>A card was double-clicked: go to that note on the desktop.</summary>
    public event EventHandler<Note>? NoteActivated;

    /// <summary>A card's close button was pressed; the app asks how to get rid of it.</summary>
    public event EventHandler<Note>? NoteCloseRequested;

    /// <summary>A card was dropped on the storage bin.</summary>
    public event EventHandler<Note>? NoteArchiveRequested;

    /// <summary>
    /// Drags carry the note's id, not the note. A DataObject marshals what it holds
    /// and Note is not serialisable, so handing over the object itself would throw.
    /// </summary>
    private const string DragFormat = "StickyNoteIt.NoteId";

    /// <summary>The storage bin was clicked.</summary>
    public event EventHandler? BinActivated;

    internal BoardWindow(IReadOnlyList<Note> notes)
    {
        InitializeComponent();
        Background = Cork;
        _notes = notes;

        // The window has to accept drops for it to see them at all; it does not take
        // any - only the bin does - but it is where the ghost card is steered from.
        AllowDrop = true;
        PreviewDragOver += (_, e) => _ghost?.MoveTo(e.GetPosition(Board));
        DragOver += (_, e) =>
        {
            e.Effects = DragDropEffects.None;    // dropped anywhere but the bin, nothing happens
            e.Handled = true;
        };

        Refresh();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // the app's note windows live inside explorer's desktop, so this process is
        // rarely the foreground one - push the board to the front explicitly, or it
        // opens behind whatever the user was working in
        DesktopPin.BringToFront(new WindowInteropHelper(this).Handle);
    }

    /// <summary>
    /// Cork: a tan ground under a scatter of lighter and darker flecks. The seed is
    /// fixed so the board looks the same every time it is opened, and the whole
    /// thing is frozen because every card sits on top of it.
    ///
    /// A fleck running off one edge is drawn again on the opposite one. Without
    /// that, every fleck the tile clipped repeats as the same half mark and the
    /// grain reads as a lattice rather than as cork.
    /// </summary>
    private static Brush BuildCork()
    {
        const double tile = 160;
        var rng = new Random(20260901);
        var grain = new DrawingGroup();
        var bounds = new Rect(0, 0, tile, tile);

        grain.Children.Add(new GeometryDrawing(
            NotePalette.Brush("#B98A57"), null, new RectangleGeometry(bounds)));

        for (int i = 0; i < 900; i++)
        {
            bool dark = rng.Next(2) == 0;
            var fleck = new SolidColorBrush(Color.FromArgb(
                (byte)rng.Next(14, 42),
                (byte)(dark ? rng.Next(105, 135) : rng.Next(215, 245)),
                (byte)(dark ? rng.Next(72, 98) : rng.Next(182, 210)),
                (byte)(dark ? rng.Next(38, 62) : rng.Next(134, 166))));
            fleck.Freeze();

            double x = rng.NextDouble() * tile;
            double y = rng.NextDouble() * tile;
            double w = 0.8 + rng.NextDouble() * 3.0;
            double h = 0.8 + rng.NextDouble() * 2.2;

            foreach (double dx in new[] { 0.0, -tile })
                foreach (double dy in new[] { 0.0, -tile })
                {
                    var at = new Rect(x + dx, y + dy, w, h);
                    if (!at.IntersectsWith(bounds)) continue;
                    grain.Children.Add(new GeometryDrawing(fleck, null, new EllipseGeometry(at)));
                }
        }

        // Baked into a bitmap rather than tiled as a drawing: a tiled DrawingBrush
        // anti-aliases its own edge and leaves a hairline grid across the board.
        // Drawn at twice the size so it stays sharp on a scaled display.
        const int pixels = (int)tile * 2;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(2, 2));
            dc.DrawDrawing(grain);
            dc.Pop();
        }

        var baked = new System.Windows.Media.Imaging.RenderTargetBitmap(
            pixels, pixels, 96 * 2, 96 * 2, PixelFormats.Pbgra32);
        baked.Render(visual);
        baked.Freeze();

        var brush = new ImageBrush(baked)
        {
            TileMode = TileMode.Tile,
            Viewport = bounds,
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill,
        };
        brush.Freeze();
        return brush;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    /// <summary>
    /// Lays the board out from the current note list. Any shuffling the cascade
    /// picked up is dropped here, so a board reopened is a board sorted by last
    /// edit again.
    /// </summary>
    public void Refresh()
    {
        Board.Children.Clear();
        _cards.Clear();
        _cascade.Clear();
        _moreBadge = null;

        List<Note> pinned = _notes
            .Where(n => !n.Archived)
            .OrderByDescending(n => n.UpdatedAt)
            .ToList();

        EmptyText.Visibility = pinned.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Every note but the last slot's gets a slot of its own.
        int singles = pinned.Count > NoteSlots ? NoteSlots - 1 : pinned.Count;
        for (int i = 0; i < singles; i++)
            Place(BuildCard(pinned[i]), Slot(i), 0);

        if (pinned.Count > NoteSlots) BuildCascade(pinned.Skip(singles).ToList(), Slot(singles));

        Place(BuildBin(), Slot(BinSlot), 0);

        // Only a cascade needs room under the bottom row; without one the board
        // would sit on an empty band of cork.
        Board.Height = Rows * CardHeight + Gap + Math.Max(0, _cascade.Count - 1) * PeekHeight;
    }

    private static Point Slot(int index) => new(
        index % Columns * (CardWidth + Gap),
        index / Columns * (CardHeight + Gap));

    private void Place(UIElement element, Point at, int z)
    {
        Canvas.SetLeft(element, at.X);
        Canvas.SetTop(element, at.Y);
        Canvas.SetZIndex(element, z);
        Board.Children.Add(element);
    }

    /// <summary>
    /// Builds the cascade for the notes that did not get a slot. They arrive newest
    /// first and stack the other way round, so the newest ends up in front.
    /// </summary>
    private void BuildCascade(List<Note> rest, Point at)
    {
        // Started one gap to the left, the whole cascade drifts right into that gap
        // instead of over the bin sitting beside it.
        _cascadeAt = new Point(at.X - Gap, at.Y);
        int shown = Math.Min(rest.Count, PileDepth);

        for (int i = shown - 1; i >= 0; i--)
        {
            Border card = BuildCard(rest[i]);
            _cascade.Add((rest[i], card));
            Board.Children.Add(card);
        }

        if (rest.Count > shown)
        {
            _moreBadge = BuildBadge(rest.Count - shown);
            Board.Children.Add(_moreBadge);
        }

        LayoutCascade(animate: false);
    }

    private void LayoutCascade(bool animate)
    {
        for (int row = 0; row < _cascade.Count; row++)
        {
            Border card = _cascade[row].Card;
            MoveTo(card, _cascadeAt.X + row * PeekWidth, _cascadeAt.Y + row * PeekHeight, animate);
            Canvas.SetZIndex(card, row + 1);
        }

        // The badge counts what the cascade could not fit, so it belongs at the back
        // of it - and above everything, since that corner is a narrow one.
        if (_moreBadge is not null)
        {
            Canvas.SetLeft(_moreBadge, _cascadeAt.X + CardWidth - 64);   // clear of the close button
            Canvas.SetTop(_moreBadge, _cascadeAt.Y + 1);
            Canvas.SetZIndex(_moreBadge, 1000);
        }
    }

    /// <summary>
    /// Restacks the cascade so a buried card ends up in front, where it lies fully
    /// visible. Merely raising it would leave it half covered by the cards stepping
    /// over it. None of this is saved: reopening the board sorts by last edit again.
    /// </summary>
    private void BringToFront(Note note)
    {
        int at = _cascade.FindIndex(entry => ReferenceEquals(entry.Note, note));
        if (at < 0 || at == _cascade.Count - 1) return;   // not in the cascade, or already in front

        (Note, Border) moved = _cascade[at];
        _cascade.RemoveAt(at);
        _cascade.Add(moved);
        LayoutCascade(animate: true);
    }

    /// <summary>
    /// Puts a card at a place on the canvas, sliding it there when the stack is
    /// being reshuffled so the eye can follow which card went where.
    /// </summary>
    private static void MoveTo(UIElement element, double x, double y, bool animate)
    {
        if (!animate)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = TimeSpan.FromMilliseconds(170);
        element.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(x, slide) { EasingFunction = ease });
        element.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(y, slide) { EasingFunction = ease });
    }

    private Border BuildCard(Note note)
    {
        NoteColor color = NotePalette.Get(note.Color);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border { Background = NotePalette.Brush(color.Header) };
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        UIElement pin = BuildPin();
        Grid.SetRow(pin, 0);
        grid.Children.Add(pin);

        // The header band of every card stays uncovered, cascade or not, so the
        // close button is always reachable.
        Button close = BuildCloseButton(color);
        close.Click += (_, _) => NoteCloseRequested?.Invoke(this, note);
        Grid.SetRow(close, 0);
        grid.Children.Add(close);

        // No ellipsis: the text simply runs past the card and is clipped, which is
        // all a glance needs.
        var text = new TextBlock
        {
            Text = note.Text,
            FontSize = 12,
            Foreground = NotePalette.Brush("#33312A"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(9, 6, 9, 4),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetRow(text, 1);
        grid.Children.Add(text);

        var card = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Background = NotePalette.Brush(color.Body),
            BorderBrush = NotePalette.Brush(color.Edge),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            ClipToBounds = true,
            Effect = CardShadow,
            Cursor = Cursors.Hand,
            ToolTip = BuildCardTip(note, color),
            Child = grid,
        };

        // Long enough to read a full note rather than the few seconds a label needs.
        ToolTipService.SetShowDuration(card, 60000);
        ToolTipService.SetInitialShowDelay(card, 400);

        // A press could still turn out to be a click, a double-click or the start of
        // a drag, so it only arms the drag; the move decides.
        Point origin = default;
        bool armed = false;

        _cards[note.Id] = card;

        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                armed = false;
                NoteActivated?.Invoke(this, note);
                return;
            }

            origin = e.GetPosition(this);
            armed = true;
            BringToFront(note);
        };

        card.MouseLeftButtonUp += (_, _) => armed = false;

        card.MouseMove += (_, e) =>
        {
            if (!armed) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                armed = false;
                return;
            }

            Vector moved = e.GetPosition(this) - origin;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            armed = false;

            // The card stays put and greys out to mark where it came from; a copy of
            // it rides the cursor so the drag has something to follow.
            Vector grabbedAt = origin - card.TranslatePoint(new Point(0, 0), this);
            ShowGhost(card, grabbedAt);         // copy it while it is still at full strength
            card.Opacity = 0.35;
            try
            {
                DragDrop.DoDragDrop(card, new DataObject(DragFormat, note.Id), DragDropEffects.Move);
            }
            finally
            {
                HideGhost();
                // An animation outranks this, so a card on its way into the bin keeps
                // fading rather than snapping back.
                card.Opacity = 1;
            }
        };
        return card;
    }

    /// <summary>
    /// What hovering a card shows: the whole note. A card is 200x150 and clips
    /// whatever does not fit, which is enough to tell one note from another but not
    /// to read one - and reading is what a glance at the board is usually for.
    ///
    /// Painted in the note's own colours so the tip reads as that note rather than
    /// as a label about it; the default tooltip chrome is cleared out from under it.
    /// </summary>
    private static ToolTip BuildCardTip(Note note, NoteColor color)
    {
        var stack = new StackPanel { MaxWidth = 420 };

        stack.Children.Add(string.IsNullOrWhiteSpace(note.Text)
            ? new TextBlock
            {
                Text = "빈 메모",
                FontSize = 12.5,
                FontStyle = FontStyles.Italic,
                Foreground = NotePalette.Brush("#8A8574"),
            }
            : new TextBlock
            {
                Text = note.Text,
                FontSize = 12.5,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                Foreground = NotePalette.Brush("#33312A"),
            });

        // The hint the tooltip used to carry on its own. It stays, under a rule, so
        // the card keeps telling a first-time user what it can do.
        stack.Children.Add(new Border
        {
            Margin = new Thickness(0, 9, 0, 0),
            Padding = new Thickness(0, 7, 0, 0),
            BorderBrush = NotePalette.Brush(color.Edge),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new TextBlock
            {
                Text = "더블클릭하면 바탕화면 메모로 / 보관은 끌어서 Storage Bin으로",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = NotePalette.Brush("#7C7259"),
            },
        });

        return new ToolTip
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HasDropShadow = true,
            Content = new Border
            {
                Background = NotePalette.Brush(color.Body),
                BorderBrush = NotePalette.Brush(color.Edge),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(11, 9, 11, 10),
                Child = stack,
            },
        };
    }

    private void ShowGhost(Border card, Vector grabbedAt)
    {
        AdornerLayer? layer = AdornerLayer.GetAdornerLayer(Board);
        if (layer is null) return;

        _ghost = new DragGhost(Board, card, grabbedAt);
        layer.Add(_ghost);
    }

    private void HideGhost()
    {
        if (_ghost is null) return;
        AdornerLayer.GetAdornerLayer(Board)?.Remove(_ghost);
        _ghost = null;
    }

    /// <summary>
    /// The card copy that rides the cursor during a drag. It paints the real card
    /// through a brush, so it looks like the note itself has been picked up.
    /// </summary>
    private sealed class DragGhost : Adorner
    {
        private readonly Brush _face;
        private readonly Size _size;
        private readonly Vector _grabbedAt;
        private Point _at = new(-9999, -9999);

        internal DragGhost(UIElement adorned, Border card, Vector grabbedAt) : base(adorned)
        {
            IsHitTestVisible = false;
            _size = new Size(card.ActualWidth, card.ActualHeight);
            _grabbedAt = grabbedAt;

            // A photograph, not a live brush: the card it copies is about to be
            // dimmed, and a live brush would dim with it. Painting the brush into a
            // DrawingVisual first also drops the card's position on the canvas,
            // which RenderTargetBitmap would otherwise bake in as an offset.
            var frame = new DrawingVisual();
            using (DrawingContext dc = frame.RenderOpen())
                dc.DrawRectangle(new VisualBrush(card), null, new Rect(_size));

            var shot = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(_size.Width * 2), (int)Math.Ceiling(_size.Height * 2),
                96 * 2, 96 * 2, PixelFormats.Pbgra32);
            shot.Render(frame);
            shot.Freeze();
            _face = new ImageBrush(shot);
        }

        internal void MoveTo(Point at)
        {
            _at = at;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_at.X < -9000) return;

            var box = new Rect(_at - _grabbedAt, _size);
            dc.PushOpacity(0.8);
            dc.DrawRectangle(_face, null, box);
            dc.Pop();
        }
    }

    /// <summary>
    /// Sends the card into the bin: it shrinks towards the bin and fades out, and
    /// only once it has gone is the note actually archived - the archive rebuilds
    /// the board, which would otherwise wipe the animation away mid-flight.
    /// </summary>
    private void FlyIntoBin(Border card, Action then)
    {
        Point target = Slot(BinSlot);
        var to = new Vector(
            target.X + CardWidth / 2 - (Canvas.GetLeft(card) + CardWidth / 2),
            target.Y + CardHeight / 2 - (Canvas.GetTop(card) + CardHeight / 2));

        var shrink = new ScaleTransform(1, 1);
        var travel = new TranslateTransform();
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        card.RenderTransform = new TransformGroup { Children = { shrink, travel } };
        Canvas.SetZIndex(card, 5000);

        // Quadratic, not cubic: cubic leaves the card sitting still for the first
        // half and then whips it away, which reads as a glitch rather than a move.
        var span = TimeSpan.FromMilliseconds(300);
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };

        travel.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to.X, span) { EasingFunction = ease });
        travel.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to.Y, span) { EasingFunction = ease });
        shrink.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.12, span) { EasingFunction = ease });
        shrink.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.12, span) { EasingFunction = ease });

        var fade = new DoubleAnimation(1, 0, span) { EasingFunction = ease };
        fade.Completed += (_, _) => then();
        card.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// The pin holding the card to the board: a domed head with a highlight, sat in
    /// the middle of the header where a real one would go. One colour for all of
    /// them - eight pastels already carry the variety.
    /// </summary>
    private static UIElement BuildPin()
    {
        // The needle emerging from under the head is what makes it read as a pin
        // rather than a dot. It runs past the header and over the note itself.
        var needle = new Path
        {
            Data = Geometry.Parse("M 6.0,7 L 8.0,7 L 7.3,20 L 6.7,20 Z"),
            Fill = Frozen(new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#B9B9C2"),
                (Color)ColorConverter.ConvertFromString("#5E5E68"),
                new Point(0, 0), new Point(1, 0))),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };

        var head = new Ellipse
        {
            Width = 11,
            Height = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Stroke = NotePalette.Brush("#7A1F19"),
            StrokeThickness = 0.6,
            Fill = Frozen(new RadialGradientBrush
            {
                GradientOrigin = new Point(0.35, 0.3),
                Center = new Point(0.4, 0.35),
                RadiusX = 0.75,
                RadiusY = 0.75,
                GradientStops = new GradientStopCollection
                {
                    new((Color)ColorConverter.ConvertFromString("#E8635A"), 0),
                    new((Color)ColorConverter.ConvertFromString("#C0392B"), 0.55),
                    new((Color)ColorConverter.ConvertFromString("#8E241B"), 1),
                },
            }),
        };

        var glint = new Ellipse
        {
            Width = 3,
            Height = 2.2,
            Fill = NotePalette.Brush("#FFFFFF"),
            Opacity = 0.65,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4.0, 2.4, 0, 0),
        };

        // Taller than the 16-high header on purpose, so the needle shows below it.
        // Tilted about the head, which leaves the head where it was and swings only
        // the needle out - a pin pushed in at an angle rather than a flat disc.
        var pin = new Grid
        {
            Width = 14,
            Height = 21,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
            IsHitTestVisible = false,      // the card underneath still takes the click
            RenderTransformOrigin = new Point(0.5, 0.26),   // the centre of the head
            RenderTransform = Frozen(new RotateTransform(28)),
        };
        pin.Children.Add(needle);          // under the head, which hides where it starts
        pin.Children.Add(head);
        pin.Children.Add(glint);
        return pin;
    }

    /// <summary>
    /// The card's close button. It sits in the 16-high header, so it is drawn as a
    /// bare glyph rather than a chrome button - and it swallows the mouse press,
    /// which keeps a click here from also restacking the cascade.
    /// </summary>
    private static Button BuildCloseButton(NoteColor color)
    {
        var chrome = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(2),
            Child = new TextBlock
            {
                Text = "✕",
                FontSize = 10,
                Foreground = NotePalette.Brush("#6B5E1F"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var button = new Button
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "이 메모 치우기 (삭제 또는 보관)",
            Template = BareTemplate(),
            Content = chrome,
        };
        button.MouseEnter += (_, _) => chrome.Background = NotePalette.Brush(color.Edge);
        button.MouseLeave += (_, _) => chrome.Background = Brushes.Transparent;
        return button;
    }

    /// <summary>A button template with no chrome of its own - just its content.</summary>
    private static ControlTemplate BareTemplate()
    {
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        return new ControlTemplate(typeof(Button)) { VisualTree = presenter };
    }

    private static Border BuildBadge(int hidden) => new()
    {
        Background = NotePalette.Brush("#4A3115"),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(7, 0, 7, 1),
        Child = new TextBlock { Text = "+" + hidden, FontSize = 10, Foreground = Brushes.White },
    };

    private Border BuildBin()
    {
        int count = _notes.Count(n => n.Archived);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = "Storage Bin",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = NotePalette.Brush("#F3E4D0"),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        stack.Children.Add(new TextBlock
        {
            Text = count.ToString(),
            FontSize = 26,
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = NotePalette.Brush("#F3E4D0"),
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        var bin = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Background = NotePalette.Brush("#3F2C1A"),
            BorderBrush = NotePalette.Brush("#8A6034"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            Cursor = Cursors.Hand,
            ToolTip = "메모를 끌어다 놓으면 보관 · 클릭하면 보관한 메모 열기",
            AllowDrop = true,
            Child = stack,
        };
        bin.MouseLeftButtonUp += (_, _) => BinActivated?.Invoke(this, EventArgs.Empty);

        void Lit(bool on)
        {
            bin.Background = NotePalette.Brush(on ? "#5C4225" : "#3F2C1A");
            bin.BorderBrush = NotePalette.Brush(on ? "#E0AC6B" : "#8A6034");
        }

        bin.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        bin.DragEnter += (_, e) => Lit(e.Data.GetDataPresent(DragFormat));
        bin.DragLeave += (_, _) => Lit(false);
        bin.Drop += (_, e) =>
        {
            Lit(false);
            if (e.Data.GetData(DragFormat) is not string id) return;

            Note? dropped = _notes.FirstOrDefault(n => n.Id == id);
            if (dropped is null) return;

            if (_cards.TryGetValue(dropped.Id, out Border? card))
                FlyIntoBin(card, () => NoteArchiveRequested?.Invoke(this, dropped));
            else
                NoteArchiveRequested?.Invoke(this, dropped);
        };
        return bin;
    }
}
