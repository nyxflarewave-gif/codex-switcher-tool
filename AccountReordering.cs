using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SwitcherTool;

public partial class MainWindow
{
    private static readonly TimeSpan ScrollFrame = TimeSpan.FromMilliseconds(16);
    private bool wheelScrolling;
    private double scrollTarget;
    private double scrollPosition;
    private double scrollVelocity;
    private TimeSpan? lastScrollFrame;
    private Button? pressedCard;
    private Point pressPoint;
    private Profile? draggingProfile;
    private Point? dragPointer;
    private DispatcherTimer? dragScrollTimer;
    private DragCard[] previewCards = [];
    private int sourceIndex;
    private int slotIndex = -1;
    private Vector grabPoint;

    private sealed record DragCard(Button Button, Point Start, Size Size, TranslateTransform Shift);

    private void WireCard(Button button, Profile profile)
    {
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (button.Content is Grid { Tag: CardFields fields } && fields.Pin.IsMouseOver)
            {
                pressedCard = null;
                return;
            }
            pressedCard = button;
            pressPoint = e.GetPosition(CardBoard);
        };
        button.PreviewMouseLeftButtonUp += (_, _) => pressedCard = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                pressedCard = null;
                return;
            }
            if (pressedCard != button || store.Profiles.Count < 2) return;
            var point = e.GetPosition(CardBoard);
            if (Math.Abs(point.X - pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressedCard = null;
            e.Handled = true;
            if (CanReorderCards()) BeginCardDrag(button, profile);
            else button.ReleaseMouseCapture();
        };
        button.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Left or Key.Right)) return;
            e.Handled = true;
            if (!CanReorderCards()) return;
            var current = store.Position(profile) - 1;
            MoveCard(profile, key == Key.Left ? current - 1 : current + 2);
        };
    }

    // Keep pointer capture inside WPF. A modal OLE drag prevents reliable wheel input.
    private void WireCardDrag()
    {
        CardScroll.PreviewMouseMove += (_, e) =>
        {
            if (draggingProfile is null) return;
            e.Handled = true;
            if (e.LeftButton != MouseButtonState.Pressed) { EndCardDrag(null); return; }
            UpdateDragPreview(e.GetPosition(CardBoard));
        };
        CardScroll.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (draggingProfile is null) return;
            e.Handled = true;
            EndCardDrag(e.GetPosition(CardBoard));
        };
        CardScroll.LostMouseCapture += (_, _) =>
        {
            if (draggingProfile is not null && !CardScroll.IsMouseCaptured) EndCardDrag(null);
        };
        CardScroll.ScrollChanged += (_, e) =>
        {
            if (e.HorizontalChange != 0 && draggingProfile is not null && dragPointer is { } p)
                UpdateDragPreview(p);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || draggingProfile is null) return;
            e.Handled = true;
            EndCardDrag(null);
        };
        Deactivated += (_, _) => EndCardDrag(null);
        Closed += (_, _) => EndCardDrag(null);
    }

    private void BeginCardDrag(Button button, Profile profile)
    {
        StopWheelScroll();
        button.ReleaseMouseCapture();
        if (!CardScroll.CaptureMouse()) return;
        draggingProfile = profile;
        StartDragPreview(button, pressPoint);
        UpdateDragPreview(Mouse.GetPosition(CardBoard));
        dragScrollTimer ??= new DispatcherTimer(ScrollFrame, DispatcherPriority.Input, DragScrollTick, Dispatcher);
        dragScrollTimer.Start();
    }

    private void EndCardDrag(Point? pointer)
    {
        if (draggingProfile is not { } profile) return;
        int? insertion = null;
        if (pointer is { } p && InsideRow(p) && previewCards.Length > 0)
        {
            UpdateDragPreview(p);
            insertion = slotIndex > sourceIndex ? slotIndex + 1 : slotIndex;
        }
        draggingProfile = null;
        pressedCard = null;
        dragScrollTimer?.Stop();
        StopWheelScroll();
        ClearDragPreview();
        if (CardScroll.IsMouseCaptured) CardScroll.ReleaseMouseCapture();
        if (insertion is { } index) MoveCard(profile, index);
    }

    private bool InsideRow(Point point) => point.X >= 0 && point.X <= CardBoard.ActualWidth
        && point.Y >= 0 && point.Y <= CardBoard.ActualHeight;

    private void StartDragPreview(Button button, Point origin)
    {
        previewCards = CardRow.Children.OfType<Button>().Select(card =>
            new DragCard(card, card.TranslatePoint(new Point(), CardRow), card.RenderSize, new TranslateTransform())).ToArray();
        sourceIndex = Array.FindIndex(previewCards, entry => entry.Button == button);
        var source = previewCards[sourceIndex];
        grabPoint = origin - button.TranslatePoint(new Point(), CardBoard);
        var profile = (Profile)button.Tag;
        var info = ProfileStore.TryInfo(profile);
        bool active = info != null && info.Identity == store.AppliedIdentity();
        var ghost = Card(profile, info, active, interactive: false);
        ghost.Margin = new Thickness(0);
        if (!NeedsSignIn(profile, info))
        {
            ghost.BorderBrush = Color("#9BC487");
            ghost.Background = Color("#253127");
        }
        ghost.Focusable = false;
        DragGhostContent.Content = ghost;
        DragGhost.Width = DropSlot.Width = source.Size.Width;
        DragGhost.Height = DropSlot.Height = source.Size.Height;
        foreach (var entry in previewCards) entry.Button.RenderTransform = entry.Shift;
        button.Opacity = 0;
        slotIndex = -1;
    }

    private void ClearDragPreview()
    {
        if (previewCards.Length == 0) return;
        previewCards[sourceIndex].Button.Opacity = 1;
        foreach (var entry in previewCards)
        {
            entry.Shift.BeginAnimation(TranslateTransform.XProperty, null);
            entry.Shift.X = 0;
            entry.Button.RenderTransform = Transform.Identity;
        }
        CardRow.UpdateLayout();
        previewCards = [];
        dragPointer = null;
        slotIndex = -1;
        DropSlot.Visibility = DragGhost.Visibility = Visibility.Collapsed;
        DragGhostContent.Content = null;
    }

    private int InsertionAt(double contentX)
    {
        // Snap the dragged center to the closest slot, regardless of where it was grabbed.
        var middle = contentX - grabPoint.X + previewCards[sourceIndex].Size.Width / 2;
        int destination = 0;
        for (int i = 1; i < previewCards.Length; i++)
        {
            var left = previewCards[i - 1];
            var right = previewCards[i];
            if (middle < (left.Start.X + left.Size.Width + right.Start.X) / 2) break;
            destination = i;
        }
        return destination > sourceIndex ? destination + 1 : destination;
    }

    private void UpdateDragPreview(Point pointer, double? scrollingTo = null)
    {
        if (previewCards.Length == 0) return;
        if (!InsideRow(pointer))
        {
            dragPointer = null;
            StopWheelScroll();
            DropSlot.Visibility = DragGhost.Visibility = Visibility.Collapsed;
            previewCards[sourceIndex].Button.Opacity = 1;
            slotIndex = -1;
            foreach (var entry in previewCards) AnimateShift(entry.Shift, 0);
            return;
        }
        dragPointer = pointer;
        var origin = CardRow.TranslatePoint(new Point(), CardBoard);
        if (scrollingTo is { } offset) origin.X += CardScroll.HorizontalOffset - offset;
        var insertion = InsertionAt(pointer.X - origin.X);
        var destination = insertion > sourceIndex ? insertion - 1 : insertion;
        if (slotIndex != destination)
        {
            for (var index = 0; index < previewCards.Length; index++)
            {
                if (index == sourceIndex) continue;
                var next = index < sourceIndex && index >= destination ? index + 1
                    : index > sourceIndex && index <= destination ? index - 1 : index;
                AnimateShift(previewCards[index].Shift, previewCards[next].Start.X - previewCards[index].Start.X);
            }
            slotIndex = destination;
            if (DragGhostContent.Content is Button { Content: Grid { Tag: CardFields fields } }
                && previewCards[sourceIndex].Button.Tag is Profile moving)
            {
                bool pinned = store.PinnedAt(moving, destination);
                fields.Pin.Content = pinned ? "on" : "off";
            }
        }

        var source = previewCards[sourceIndex];
        source.Button.Opacity = 0;
        var slot = previewCards[destination];
        Canvas.SetLeft(DropSlot, Math.Round(origin.X + slot.Start.X));
        Canvas.SetTop(DropSlot, Math.Round(origin.Y + slot.Start.Y));
        Canvas.SetLeft(DragGhost, Math.Clamp(pointer.X - grabPoint.X, 0, Math.Max(0, CardBoard.ActualWidth - source.Size.Width)));
        var ceiling = Math.Max(-3, CardBoard.ActualHeight - source.Size.Height);
        Canvas.SetTop(DragGhost, Math.Clamp(pointer.Y - grabPoint.Y - 4, -3, ceiling));
        DropSlot.Visibility = DragGhost.Visibility = Visibility.Visible;
    }

    private static void AnimateShift(TranslateTransform shift, double next)
    {
        var current = shift.X;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = next;
        if (Math.Abs(current - next) < .5) return;
        shift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(current, next, TimeSpan.FromMilliseconds(145))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void DragScrollTick(object? sender, EventArgs e)
    {
        if (draggingProfile is null || dragPointer is not { } pointer || CardScroll.ScrollableWidth <= 0) return;
        var width = CardScroll.ViewportWidth;
        if (wheelScrolling) return;
        var dx = 13 * (Math.Clamp((pointer.X - width + 48) / 48, 0, 1) - Math.Clamp((48 - pointer.X) / 48, 0, 1));
        if (dx == 0) return;
        var offset = Math.Clamp(CardScroll.HorizontalOffset + dx, 0, CardScroll.ScrollableWidth);
        CardScroll.ScrollToHorizontalOffset(offset);
        UpdateDragPreview(pointer, offset);
    }

    internal void ShowDragPreview()
    {
        UpdateLayout();
        if (CardRow.Children.Count < 3) return;
        var source = (Button)CardRow.Children[2];
        var origin = source.TranslatePoint(new Point(38, 25), CardBoard);
        StartDragPreview(source, origin);
        UpdateDragPreview(new Point(origin.X - 184, origin.Y + 8));
    }

    private bool CanReorderCards()
    {
        if (!busy && !importing && !autoChecking && draggingProfile is null) return true;
        Status(L.T("Дождитесь окончания проверки"));
        return false;
    }

    private void ToggleCardPin(Profile profile)
    {
        if (!CanReorderCards()) return;
        try
        {
            StopWheelScroll();
            store.TogglePin(profile);
            Render();
            if (cards.TryGetValue(profile, out var card))
            {
                card.Button.BringIntoView();
                if (card.Button.Content is Grid { Tag: CardFields fields }) fields.Pin.Focus();
            }
            Status(profile.Pinned ? L.T("Профиль закреплён") : L.T("Профиль откреплён"), true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Status(L.T("Ошибка сохранения порядка")); }
    }

    private void MoveCard(Profile profile, int insertion)
    {
        try
        {
            bool wasPinned = profile.Pinned;
            if (!store.Move(profile, insertion)) return;
            selected = profile;
            Render();
            if (CardRow.Children.OfType<Button>().FirstOrDefault(card => card.Tag == profile) is { } card)
            {
                card.Focus();
                card.BringIntoView();
            }
            Status(wasPinned == profile.Pinned
                ? L.F("Новая позиция · {0}", store.Position(profile))
                : profile.Pinned ? L.T("Профиль закреплён") : L.T("Профиль откреплён"), true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Status(L.T("Ошибка сохранения порядка")); }
    }

    private void ScrollCards(object sender, MouseWheelEventArgs e)
    {
        if (CardScroll.ScrollableWidth <= 0) return;
        ScrollByWheel(e.Delta);
        e.Handled = true;
    }

    private void ScrollByWheel(int delta)
    {
        var previous = wheelScrolling ? scrollTarget : CardScroll.HorizontalOffset;
        scrollTarget = Math.Clamp(previous - delta / 120.0 * (CardWidth + CardGap) * (draggingProfile is null ? 2 : 1), 0, CardScroll.ScrollableWidth);
        if (!wheelScrolling && Math.Abs(scrollTarget - previous) >= .5)
        {
            scrollPosition = previous;
            scrollVelocity = 0;
            lastScrollFrame = null;
            wheelScrolling = true;
            CompositionTarget.Rendering += ScrollTick;
        }
    }

    private void ScrollTick(object? sender, EventArgs e)
    {
        AdvanceWheel(((RenderingEventArgs)e).RenderingTime);
    }

    private void AdvanceWheel(TimeSpan frame)
    {
        var previousFrame = lastScrollFrame;
        lastScrollFrame = frame;
        if (previousFrame is null || frame <= previousFrame.Value) return;

        var elapsed = Math.Min(.033, (frame - previousFrame.Value).TotalSeconds);
        var goal = Math.Clamp(scrollTarget, 0, CardScroll.ScrollableWidth);
        const double response = 18;
        // Step a critically damped spring while retaining velocity across wheel events.
        var distance = scrollPosition - goal;
        var slope = scrollVelocity + response * distance;
        var decay = Math.Exp(-response * elapsed);
        var next = goal + (distance + slope * elapsed) * decay;
        scrollPosition = Math.Clamp(next, 0, CardScroll.ScrollableWidth);
        scrollVelocity = scrollPosition == next ? (scrollVelocity - response * slope * elapsed) * decay : 0;

        if (Math.Abs(goal - scrollPosition) <= .5 && Math.Abs(scrollVelocity) <= 8)
        {
            CardScroll.ScrollToHorizontalOffset(goal);
            StopWheelScroll();
        }
        else
            CardScroll.ScrollToHorizontalOffset(scrollPosition);
    }

    private void StopWheelScroll()
    {
        if (!wheelScrolling) return;
        wheelScrolling = false;
        CompositionTarget.Rendering -= ScrollTick;
    }
}
