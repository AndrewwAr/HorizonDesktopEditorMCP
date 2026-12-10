using System.Drawing;
using System.Text.RegularExpressions;

sealed partial class EditorWindow
{
    public async Task<string[]> ReadEditorConsole(string? filter)
    {
        if (filter is not null && !Regex.IsMatch(filter, @"\A[A-Za-z0-9]{0,30}\z"))
            throw new InvalidOperationException("Use up to 30 ASCII letters or digits for the Console filter.");
        var bounds = WindowsInput.Bounds(handle);
        var left = bounds.Left + 300;
        var width = bounds.Width - 600;
        var tabs = await ReadRegion(new Rectangle(left, bounds.Top + bounds.Height * 45 / 100, 390,
            bounds.Height * 38 / 100));
        Point console = FindLabel(tabs, "Console");
        var output = Rectangle.FromLTRB(left, console.Y + 13, left + width, bounds.Bottom - 8);
        var scan = await ReadRegion(output);
        if (!IsConsole(scan))
        {
            WindowsInput.Click(handle, console);
            for (int attempt = 0; attempt < 5 && !IsConsole(scan); attempt++)
            {
                await Task.Delay(220);
                scan = await ReadRegion(output);
            }
        }
        if (!IsConsole(scan)) throw new InvalidOperationException("Could not verify the active Console panel.");
        if (filter is not null)
        {
            WindowsInput.Click(handle, new Point(output.Right - 240, console.Y + 35));
            WindowsInput.SetConsoleFilter(handle, filter);
            scan = await ReadRegion(output);
            if (filter.Length > 0 && !scan.Lines.Any(line => line.Text.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Could not verify the typed Console filter.");
            if (ScrollConsoleToNewest(output, scan)) scan = await ReadRegion(output);
        }
        return scan.Lines.Select(line => line.Text).ToArray();
    }

    private bool ScrollConsoleToNewest(Rectangle output, Scan scan)
    {
        var source = scan.Lines.SelectMany(line => line.Words).FirstOrDefault(word => Same(word.Text, "Source"));
        if (source is null) return false;
        int top = Center(source, scan).Y + 14;
        int bottom = output.Bottom - 2;
        if (bottom - top < 45) return false;

        // Inspect the scrollbar at the right edge of the Console list, outside the message columns.
        var track = Rectangle.FromLTRB(output.Right - 29, top, output.Right - 12, bottom);
        using var pixels = Capture(track);
        for (int x = track.Width / 2 - 3; x <= track.Width / 2 + 3; x++)
        {
            int first = -1;
            for (int y = 0; y <= track.Height; y++)
            {
                var color = y == track.Height ? Color.Empty : pixels.GetPixel(x, y);
                bool thumb = color.R is >= 45 and <= 105 && color.G >= 56 && color.B - color.R is >= 12 and <= 45;
                if (thumb)
                {
                    if (first < 0) first = y;
                    continue;
                }
                if (first >= 0 && y - first >= 14 && y - first < track.Height - 4)
                {
                    if (y < track.Height - 8)
                        WindowsInput.Drag(handle, new Point(track.Left + x, track.Top + (first + y) / 2),
                            new Point(track.Left + x, track.Bottom - 1));
                    WindowsInput.Scroll(handle, new Point(track.Left - 55, top + track.Height / 2), -8);
                    return true;
                }
                first = -1;
            }
        }
        return false;
    }

    private static bool IsConsole(Scan scan)
    {
        var words = scan.Lines.SelectMany(line => line.Words).Select(word => word.Text).ToArray();
        return new[] { "Message", "Object", "Source" }.All(label => words.Any(word => Same(word, label)));
    }
}
