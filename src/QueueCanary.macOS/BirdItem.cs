using AppKit;
using CoreGraphics;
using Foundation;
using QueueCanary.Core;

namespace QueueCanary.Mac;

/// Draws the bird in the menu bar. Each state has its own badge as well as its own color.
internal sealed class BirdItem(NSStatusBarButton button) : IObserver<Bird>
{
    public void OnNext(Bird bird)
    {
        var (color, badge) = bird.Mood switch
        {
            Mood.Failed => (NSColor.SystemRed, "xmark.circle"),
            Mood.NeedsYou => (NSColor.SystemOrange, "hand.raised.fill"),
            Mood.Waiting => (NSColor.SystemOrange, "clock"),
            Mood.Offline => (NSColor.Label, "wifi.slash"),
            _ => (NSColor.Label, "")
        };
        button.Image = Draw(color, bird.Mood, badge, bird.Stale);
        // The text already says how many need the user. The count stands alone only when there is no text.
        string text = bird.Text.Length > 0 ? bird.Text
            : bird is { Mood: Mood.NeedsYou, Count: > 0 } ? bird.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        button.AttributedTitle = new NSAttributedString(text.Length > 0 ? " " + text : "", new NSStringAttributes
        {
            ForegroundColor = color, Font = NSFont.MenuBarFontOfSize(0)
        });
        button.AlphaValue = bird.Mood == Mood.Offline ? 0.55f : 1;
        button.ToolTip = bird.Label;
        ((NSView)button).AccessibilityLabel = bird.Label;
    }

    /// The bird's own width in points. A badge, when there is one, is drawn to its right.
    internal const int Body = 19;

    /// Up to this point across, only the bird is drawn. The dot of a working bird starts here and overlaps the bird.
    internal const int Clear = Body - 2;

    private static NSImage Draw(NSColor color, Mood mood, string badge, bool stale)
    {
        const int height = 18, body = Body;
        int width = mood == Mood.Quiet ? body : mood == Mood.Working ? body + 5 : body + 15;
        var image = NSImage.ImageWithSize(new CGSize(width, height), false, _ =>
        {
            // An old reading keeps its state, color and badge, and loses the fill.
            Symbol(stale ? "bird" : "bird.fill", color, 14, new CGRect(0, 0, body, height));
            if (mood == Mood.Working)
            {
                NSColor.SystemBlue.SetFill();
                NSBezierPath.FromOvalInRect(new CGRect(Clear, 1.5, 6.5, 6.5)).Fill();
            }
            if (badge.Length > 0) Symbol(badge, color, 11, new CGRect(body + 1, 0, width - body - 1, height));
            return true;
        });
        // Only a template follows the menu bar's own color and highlight. A tint needs the real colors.
        image.Template = mood is Mood.Quiet or Mood.Offline;
        return image;
    }

    private static void Symbol(string name, NSColor color, float size, CGRect area)
    {
        if (NSImage.GetSystemSymbol(name, null) is not { } symbol) return;
        var style = NSImageSymbolConfiguration.Create(size, NSFontWeight.Medium)
            .Create(NSImageSymbolConfiguration.Create([color]));
        if (symbol.GetImage(style) is not { } drawn) return;
        var at = new CGPoint(area.X + (area.Width - drawn.Size.Width) / 2, area.Y + (area.Height - drawn.Size.Height) / 2);
        drawn.Draw(new CGRect(at, drawn.Size));
    }

    public void OnError(Exception error) => Console.Error.WriteLine(error);
    public void OnCompleted() { }
}
