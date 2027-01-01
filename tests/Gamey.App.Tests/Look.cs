using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Gamey.App.Tests;

/// <summary>Looks at a window the way a person does: finds things by the text on them, and notices text that is cut off.</summary>
public static class Look
{
    /// <summary>Everything visible is readable: no line is lower than its letters, no text is squeezed, nothing leaves the window sideways.</summary>
    public static void Check(Window window, string page)
    {
        var faults = new List<string>();
        foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0 && Words(t).Length > 0))
        {
            var (words, layout) = (Words(text), text.TextLayout);
            if (!double.IsNaN(text.LineHeight) && text.LineHeight < text.FontSize * 1.17) faults.Add($"“{words}”: {text.LineHeight} px lines for {text.FontSize} px letters");
            if (layout.Height > text.Bounds.Height + 1) faults.Add($"“{words}”: needs {layout.Height} px of height and has {text.Bounds.Height}");
            if (text.TextTrimming == Avalonia.Media.TextTrimming.None && layout.Width > text.Bounds.Width + 1) faults.Add($"“{words}”: needs {layout.Width} px of width and has {text.Bounds.Width}");
            var left = text.TranslatePoint(default, window)!.Value.X;
            if (left < 0 || left + text.Bounds.Width > window.Bounds.Width) faults.Add($"“{words}”: is partly outside the window");
        }
        // No two texts lie on each other. What scrolls away under something else is cut off there and doesn't count.
        var seen = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0 && Words(t).Length > 0 && t.FindAncestorOfType<TextBox>() is null && !Behind(window, t)).Select(t => (Text: t, Area: Seen(window, t))).ToList();
        foreach (var (text, area) in seen)
            if (area is { Width: > 0, Height: > 5 } && area.Width < Math.Min(text.TextLayout.Width, text.Bounds.Width) - 2) faults.Add($"“{Words(text)}”: is cut off at the side");
        for (var i = 0; i < seen.Count; i++)
            for (var k = i + 1; k < seen.Count; k++)
                if (seen[i].Area.Intersect(seen[k].Area) is { Width: > 2, Height: > 5 }) faults.Add($"“{Words(seen[i].Text)}” and “{Words(seen[k].Text)}” lie on each other");
        Assert.True(faults.Count == 0, $"{page}, {window.Width} px wide:\n{string.Join("\n", faults)}");
    }

    /// <summary>The part of a text that can be seen: its letters, without what a scrolling list or a panel cuts off.</summary>
    private static Rect Seen(Window window, TextBlock text)
    {
        var letters = new Rect(text.TranslatePoint(default, window)!.Value, new Size(Math.Min(text.TextLayout.Width, text.Bounds.Width), text.Bounds.Height));
        foreach (var parent in text.GetVisualAncestors().Where(v => v.ClipToBounds)) letters = letters.Intersect(new Rect(parent.TranslatePoint(default, window)!.Value, parent.Bounds.Size));
        return letters;
    }

    /// <summary>Presses the one visible button with this text (or this name for screen readers) with the mouse, where it is on the screen.</summary>
    public static void Click(this Window window, string text)
    {
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Dispose();
        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && !Behind(window, b)).ToList();
        var found = buttons.Where(b => Says(b, text)).ToList();
        Assert.True(found.Count == 1, $"{found.Count} buttons say “{text}”. There are: {string.Join(" | ", buttons.Select(b => string.Join(" ", b.GetVisualDescendants().OfType<TextBlock>().Select(Words))))}");
        var button = found[0];
        Assert.True(button.IsEffectivelyEnabled, $"“{text}” can't be pressed.");
        button.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Dispose();
        window.ClickAt(Centre(window, button));
    }

    public static void ClickAt(this Window window, Point point)
    {
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    public static bool Shows(this Window window, string text)
    {
        Dispatcher.UIThread.RunJobs();
        return window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && Words(t).Contains(text));
    }

    public static Point Centre(Window window, Visual of) => of.TranslatePoint(new Point(of.Bounds.Width / 2, of.Bounds.Height / 2), window)!.Value;

    private static bool Says(Button button, string text) => Avalonia.Automation.AutomationProperties.GetName(button) == text
        || button.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Parent is not Border { Classes: var c } || !c.Contains("tag")).Any(t => Words(t) == text);

    /// <summary>With a question open the page below it can't be reached.</summary>
    private static bool Behind(Window window, Visual button) =>
        On<Views.RemoveDialogView>(window, button) || On<Views.TourView>(window, button);

    private static bool On<T>(Window window, Visual button) where T : Visual => window.GetVisualDescendants().OfType<T>().Any(d => d.IsEffectivelyVisible) && button.FindAncestorOfType<T>() is null;

    private static string Words(TextBlock text) => text.Inlines is { Count: > 0 } inlines ? inlines.Text ?? "" : text.Text ?? "";
}
