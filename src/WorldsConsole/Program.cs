using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

return await Run(args);

static async Task<int> Run(string[] args)
{
    try
    {
        bool read = args is ["entity", "position", "--world", _, "--name", _];
        bool write = args is ["entity", "set-position", "--world", _, "--name", _, "--axis", _, "--value", _];
        if (!read && !write)
        {
            var response = await RunEditorCommand(args);
            Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions()));
            return 0;
        }
        if (string.IsNullOrWhiteSpace(args[3]) || string.IsNullOrWhiteSpace(args[5]))
        {
            throw new InvalidOperationException(
                "Use entity position --world WORLD --name ENTITY, or entity set-position --world WORLD --name ENTITY --axis x|y|z --value NUMBER.");
        }
        string world = args[3], name = args[5];
        int axis = -1;
        decimal value = 0;
        if (write && ((axis = Array.IndexOf(new[] { "x", "y", "z" }, args[7])) < 0 ||
            !decimal.TryParse(args[9], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) || decimal.Round(value, 2) != value ||
            value < -10000 || value > 10000))
            throw new InvalidOperationException("Use axis x, y, or z and a value from -10000 to 10000 with up to two decimal places.");

        using var desktopLock = WindowsInput.AcquireDesktop();
        WindowsInput.SetPerMonitorDpi();
        var editor = new EditorWindow(world);
        var before = await editor.SelectAndReadPosition(name);
        var result = write ? await editor.SetPositionAxis(name, before, axis, value) : before;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true, world, entity = name, worldId = editor.WorldId,
            position = new { x = result.Values[0], y = result.Values[1], z = result.Values[2] },
            previousPosition = write ? new { x = before.Values[0], y = before.Values[1], z = before.Values[2] } : null,
            source = "Properties / Attributes / Position"
        }, JsonOptions()));
        return 0;
    }
    catch (Exception error)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = error.Message }));
        return 1;
    }
}

static JsonSerializerOptions JsonOptions() => new()
{
    WriteIndented = true,
    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
};

static async Task<object> RunEditorCommand(string[] args)
{
    string? expectedWorldId = null;
    if (args.Length >= 5 && args[^2] == "--expect-id")
    {
        expectedWorldId = args[^1];
        args = args[..^2];
    }
    if (args.Length < 3 || args[1] != "--world" || string.IsNullOrWhiteSpace(args[2]))
        throw new InvalidOperationException("Pass an editor command and --world WORLD.");
    string command = args[0], world = args[2];
    using var desktopLock = WindowsInput.AcquireDesktop();
    WindowsInput.SetPerMonitorDpi();
    var editor = new EditorWindow(world);
    string worldId = editor.WorldId;
    if (expectedWorldId is not null && worldId != expectedWorldId)
        throw new InvalidOperationException("The open editor world ID changed. Recheck the active world before retrying.");
    switch (command)
    {
        case "get-state" when args.Length == 3:
            return new { ok = true, world, worldId, editor = await editor.InspectState() };
        case "capture-viewport" when args.Length == 3:
            return new { ok = true, world, worldId, png = editor.CaptureViewport() };
        case "capture-clean-viewport" when args.Length == 3:
            await editor.ClearSelection();
            return new { ok = true, world, worldId, selected = Array.Empty<string>(), png = editor.CaptureViewport() };
        case "read-editor-console" when args.Length is 3 or 4:
            return new { ok = true, world, worldId, lines = await editor.ReadEditorConsole(args.Length == 4 ? args[3] : null) };
        case "list-hierarchy" when args.Length == 3:
            return new { ok = true, world, worldId, scope = "visible_hierarchy_rows",
                rows = await editor.ListHierarchy() };
        case "select-entities" when args.Length == 4:
            return new { ok = true, world, worldId, selected = new[] { await editor.SelectEntity(args[3]) } };
        case "clear-selection" when args.Length == 3:
            await editor.ClearSelection();
            return new { ok = true, world, worldId, selected = Array.Empty<string>() };
        case "inspect-entity" when args.Length == 4:
            return new { ok = true, world, worldId, entity = args[3],
                properties = await editor.InspectEntity(args[3]) };
        case "create-trigger-zone" when args.Length == 3:
            return new { ok = true, world, worldId, entity = await editor.CreateTriggerZone() };
        case "create-primitive" when args.Length == 5:
            return new { ok = true, world, worldId, entity = await editor.CreatePrimitive(args[3], args[4]) };
        case "rename-entity" when args.Length == 5:
            return new { ok = true, world, worldId, entity = await editor.RenameEntity(args[3], args[4]) };
        case "set-entity-motion" when args.Length == 5:
            return new { ok = true, world, worldId, entity = args[3], motion = await editor.SetMotion(args[3], args[4]) };
        case "set-position-vector" when args.Length == 7:
            var target = args[4..].Select(arg => decimal.Parse(arg, CultureInfo.InvariantCulture)).ToArray();
            if (target.Any(value => Math.Abs(value) > 10000 || decimal.Round(value, 2) != value))
                throw new InvalidOperationException("Use position coordinates between -10000 and 10000, with up to two decimals.");
            return new { ok = true, world, worldId, entity = args[3],
                position = await editor.SetPositionVector(args[3], target) };
        case "configure-trigger-zone" when args.Length == 7:
            return new { ok = true, world, worldId, entity = args[3],
                change = await editor.ConfigureTriggerZone(args[3], args[4], args[5], args[6]) };
        case "attach-script" when args.Length == 5:
            return new { ok = true, world, worldId, entity = args[3],
                attachment = await editor.AttachScript(args[3], args[4]) };
        case "remove-motion-observer" when expectedWorldId is not null &&
            (args.Length == 4 || args is [_, _, _, _, "allow-unattached"]):
            await editor.RemoveMotionObserver(args[3], args.Length == 5);
            return new { ok = true, world, worldId, removed = args[3] };
        case "preview-start" when args.Length == 3:
        case "preview-stop" when args.Length == 3:
            return new { ok = true, world, worldId, preview = await editor.SetPreview(command == "preview-start") };
        case "set-world-simulation" when args is [_, _, _, "on" or "off"]:
            return new { ok = true, world, worldId, simulation = await editor.SetWorldSimulation(args[3] == "on") };
        case "preview-move" when args.Length == 5:
            return new { ok = true, world, worldId, movement = await editor.MoveInPreview(args[3], args[4]) };
        case "preview-probe-events" when args.Length == 4:
            return new { ok = true, world, worldId, probe = EditorWindow.ReadApproachEvents(args[3]) };
        case "set-transform" when args.Length == 7:
            var row = args[4] switch
            {
                "position" => "Position",
                "rotation" => "Rotation",
                "scale" => "Scale",
                _ => throw new InvalidOperationException("Use position, rotation, or scale.")
            };
            int axis = Array.IndexOf(new[] { "x", "y", "z" }, args[5]);
            if (axis < 0 || !decimal.TryParse(args[6], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) || decimal.Round(value, 2) != value ||
                value < -10000 || value > 10000)
                throw new InvalidOperationException("Use axis x, y, or z and a value from -10000 to 10000 with up to two decimal places.");
            var change = await editor.SetTransform(args[3], row, axis, value);
            return new { ok = true, world, worldId, entity = args[3], component = args[4], axis = args[5],
                previous = EditorWindow.Vector(change.Before), current = EditorWindow.Vector(change.After),
                source = $"Properties / Attributes / {row}" };
        default:
            throw new InvalidOperationException("Unknown editor command or argument count.");
    }
}

sealed partial class EditorWindow
{
    private readonly nint handle;
    private readonly OcrEngine ocr;
    public string WorldId { get; }
    private string Title { get; }

    public EditorWindow(string world)
    {
        string prefix = $"Worlds Desktop Editor - {world} - ";
        using var processes = new ProcessList(Process.GetProcessesByName("horizon"));
        var matches = processes.Items.Where(p => p.MainWindowHandle != 0 &&
            p.MainWindowTitle.StartsWith(prefix, StringComparison.Ordinal) &&
            p.MainWindowTitle[prefix.Length..].All(char.IsAsciiDigit) &&
            p.MainWindowTitle.Length > prefix.Length).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Expected one open Worlds editor for '{world}', found {matches.Length}.");
        handle = matches[0].MainWindowHandle;
        Title = matches[0].MainWindowTitle;
        WorldId = Title[prefix.Length..];
        ocr = OcrEngine.TryCreateFromLanguage(new Language("en-US")) ??
            throw new InvalidOperationException("Windows English OCR is unavailable.");
        WindowsInput.Focus(handle);
    }

    public async Task<PositionReading> SelectAndReadPosition(string name)
    {
        await SelectEntity(name);
        return await ReadPosition(name);
    }

    public async Task<object> InspectState()
    {
        var hierarchy = await Read(Panel.Left);
        var properties = await Read(Panel.Right);
        var bounds = WindowsInput.Bounds(handle);
        var rows = HierarchyRows(hierarchy);
        return new { title = Title, window = new { width = bounds.Width, height = bounds.Height },
            hierarchyVisible = hierarchy.Lines.Any(line => Same(line.Text, "Hierarchy")),
            propertiesVisible = properties.Lines.Any(line => Same(line.Text, "Properties")),
            visibleSelection = rows.Where(row => row.Selected).Select(row => row.Name).ToArray() };
    }

    public async Task<object[]> ListHierarchy()
    {
        var hierarchy = await GetHierarchy();
        return HierarchyRows(hierarchy).Select((row, index) => (object)new
        {
            index, name = row.Name, selected = row.Selected, indentationPixels = row.Indent
        }).ToArray();
    }

    public async Task<string> SelectEntity(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Pass a nonempty entity name.");

        var hierarchy = await GetHierarchy();
        var matches = HierarchyRows(hierarchy).Where(row => SamePropertyName(row.Name, name)).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Expected one visible Hierarchy row named '{name}', found {matches.Length}.");
        WindowsInput.Click(handle, matches[0].Point);

        for (int attempt = 0; attempt < 4; attempt++)
        {
            var current = HierarchyRows(await Read(Panel.Left));
            var selected = current.Where(row => row.Selected).Select(row => row.Name).ToArray();
            if (selected.Length == 1 && SamePropertyName(selected[0], name))
                return name;
            await Task.Delay(200);
        }
        throw new InvalidOperationException("Could not verify the requested selection from the visible Hierarchy.");
    }

    public async Task ClearSelection()
    {
        var hierarchy = await GetHierarchy();
        var rows = HierarchyRows(hierarchy);
        if (!rows.Any(row => row.Selected)) return;
        WindowsInput.HoldKey(handle, 0x1B, 110);
        var current = await Read(Panel.Left);
        if (!HierarchyRows(current).Any(row => row.Selected)) return;

        int blankY = rows.Max(row => row.Point.Y) + 38;
        if (blankY >= hierarchy.Area.Bottom - 20)
            throw new InvalidOperationException("Stop simulation or scroll to the bottom of Hierarchy before clearing selection.");
        WindowsInput.Click(handle, new Point(hierarchy.Area.Left + 120, blankY));
        if (HierarchyRows(await Read(Panel.Left)).Any(row => row.Selected))
            throw new InvalidOperationException("Could not verify that the visible selection was cleared.");
    }

    private async Task<Scan> GetHierarchy()
    {
        var hierarchy = await Read(Panel.Left);
        if (!hierarchy.Lines.Any(line => Same(line.Text, "Hierarchy")))
        {
            var toolbar = await Read(Panel.Toolbar);
            var scripts = toolbar.Lines.SingleOrDefault(line => Same(line.Text, "Scripts in this world"));
            Point? toggle = scripts is not null ? Center(scripts.Words[0], toolbar) :
                hierarchy.Lines.Any(line => Same(line.Text, "Scripts")) &&
                toolbar.Lines.Any(line => Same(line.Text, "Script conflicts"))
                    ? new Point(toolbar.Area.Left + 90, toolbar.Area.Top + 19)
                    : null;
            if (toggle is Point button)
            {
                WindowsInput.Click(handle, button);
                hierarchy = await Read(Panel.Left);
                if (!hierarchy.Lines.Any(line => Same(line.Text, "Hierarchy")))
                {
                    WindowsInput.Click(handle, button);
                    hierarchy = await Read(Panel.Left);
                }
            }
        }
        if (!hierarchy.Lines.Any(line => Same(line.Text, "Hierarchy")))
            throw new InvalidOperationException("The Hierarchy panel must be visible.");

        return hierarchy;
    }

    private static HierarchyRow[] HierarchyRows(Scan scan)
    {
        if (!scan.Lines.Any(line => Same(line.Text, "Hierarchy"))) return [];
        var search = scan.Lines.FirstOrDefault(line => line.Text.Contains("Search hierarchy", StringComparison.OrdinalIgnoreCase));
        int top = search is null ? scan.Area.Top + 80 : Center(search.Words[0], scan).Y + 23;
        var rows = scan.Lines.Where(line => line.Words.Count > 0)
            .Select(line => (Line: line, Point: Center(line.Words[0], scan)))
            .Where(row => row.Point.Y >= top && row.Line.Text.Any(char.IsLetterOrDigit))
            .OrderBy(row => row.Point.Y)
            .Select(row =>
            {
                string name = row.Line.Text.Trim();
                var first = row.Line.Words[0];
                // Some hierarchy icons are recognized as isolated punctuation.
                if (row.Line.Words.Count > 1 && !first.Text.Any(char.IsLetterOrDigit))
                {
                    first = row.Line.Words[1];
                    name = name[row.Line.Words[0].Text.Length..].Trim();
                }
                var point = Center(first, scan);
                return new HierarchyRow(name, point, scan.SelectedRows[point.Y - scan.Area.Top],
                    (int)(first.BoundingRect.X / 2));
            }).ToArray();
        return rows;
    }

    public async Task<PositionReading> SetPositionAxis(string name, PositionReading before, int axis, decimal value)
        => await SetTransformAxis(name, "Position", before, axis, value);

    public async Task<(decimal?[] Before, decimal?[] After)> SetTransform(string name, string row, int axis, decimal value)
    {
        await SelectEntity(name);
        var before = await ReadPosition(name, row);
        var after = await SetTransformAxis(name, row, before, axis, value);
        return (before.Values, after.Values);
    }

    public static object Vector(decimal?[] values) => new Dictionary<string, decimal?>
    {
        ["x"] = values[0], ["y"] = values[1], ["z"] = values[2]
    };

    public async Task<object> InspectEntity(string name)
    {
        await SelectEntity(name);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var properties = await Read(Panel.Right);
            if (MatchesProperties(properties, name))
            {
                var transform = new Dictionary<string, object>();
                var unreadRows = new List<string>();
                foreach (string row in new[] { "Position", "Rotation", "Scale" })
                {
                    var reading = await ReadTransformRow(properties, row);
                    if (reading is null) unreadRows.Add(row);
                    else transform.Add(row.ToLowerInvariant(), Vector(reading.Values));
                }
                if (transform.Count > 0)
                    return new { transform, unreadRows, source = "visible Properties / Attributes" };
            }
            await Task.Delay(200);
        }
        throw new InvalidOperationException($"Could not read Properties for '{name}'.");
    }

    private async Task<PositionReading> SetTransformAxis(string name, string row, PositionReading before, int axis, decimal value)
    {
        if (before.Values[axis] is null)
            throw new InvalidOperationException($"Could not read the requested {row} field before editing.");
        if (before.Values[axis] == value)
            return before;
        WindowsInput.Click(handle, before.Fields[axis]);
        WindowsInput.ReplaceNumericText(handle, value.ToString("0.##", CultureInfo.InvariantCulture));
        var after = await ReadPosition(name, row);
        var expected = (decimal?[])before.Values.Clone();
        expected[axis] = value;
        if (!after.Values.SequenceEqual(expected))
            throw new InvalidOperationException(
                $"{row} edit did not match the request. Properties now shows ({string.Join(", ", after.Values)}).");
        return after;
    }

    private const int PropertiesNameRegionHeight = 142;

    private static bool MatchesProperties(Scan scan, string name) =>
        scan.Lines.Any(line => Same(line.Text, "Properties")) &&
        scan.Lines.Any(line => SamePropertyName(line.Text, name) && Center(line.Words[0], scan).Y < scan.Area.Top + PropertiesNameRegionHeight);

    private static bool SamePropertyName(string scanned, string name) =>
        Same(scanned, name) || Same(scanned.Replace('—', '_'), name) ||
        Same(scanned.Replace(" ", ""), name.Replace(" ", "")) ||
        (name.EndsWith('D') && scanned.EndsWith('o') && Same(scanned[..^1], name[..^1]));

    private async Task<PositionReading> ReadPosition(string name, string row = "Position", bool allowPartial = false)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var properties = await Read(Panel.Right);
            if (MatchesProperties(properties, name))
            {
                var reading = await ReadTransformRow(properties, row);
                if (reading is not null && (allowPartial || row != "Position" || reading.Values.All(value => value.HasValue)))
                    return reading;
            }
            await Task.Delay(200);
        }
        throw new InvalidOperationException($"Could not verify '{name}' and its {row} values in Properties.");
    }

    private async Task<PositionReading?> ReadTransformRow(Scan properties, string row)
    {
        var precise = FindTransform(properties, row);
        if (precise is not null) return precise;
        var words = properties.Lines.SelectMany(line => line.Words).ToArray();
        var label = words.FirstOrDefault(word => Same(word.Text, row));
        if (label is null) return null;

        int y = Center(label, properties).Y;
        var anchor = row == "Position" ? FindTransform(properties, "Scale") : FindTransform(properties, "Position");
        var points = (anchor?.Fields.Select(point => point.X).ToArray() ??
            new[] { properties.Area.Right - 179, properties.Area.Right - 114, properties.Area.Right - 50 })
            .Select(x => new Point(x, y)).ToArray();
        var values = new decimal?[3];
        for (int index = 0; index < points.Length; index++)
        {
            var point = points[index];
            var field = string.Concat(words.Where(word =>
            {
                var center = Center(word, properties);
                return Math.Abs(center.Y - y) <= 5 && Math.Abs(center.X - point.X) <= 18;
            }).OrderBy(word => word.BoundingRect.X).Select(word => word.Text));
            if (Environment.GetEnvironmentVariable("WORLDS_CONSOLE_TRACE") == "1")
                Console.Error.WriteLine($"{row} axis {index} at {point.X}: {field}");
            if (decimal.TryParse(NormalizeMinus(field).Replace('O', '0').Replace('o', '0'),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsed))
                values[index] = parsed;
            else
                values[index] = await ReadNumericField(point);
        }
        return values.Any(value => value.HasValue) ? new PositionReading(values, points) : null;
    }

    private async Task<decimal?> ReadNumericField(Point point)
    {
        using var field = Capture(new Rectangle(point.X - 20, point.Y - 9, 41, 19));
        using var enlarged = new Bitmap(184, 96);
        using (var graphics = Graphics.FromImage(enlarged)) graphics.Clear(Color.White);
        for (int x = 0; x < field.Width; x++)
            for (int y = 0; y < field.Height; y++)
            {
                var color = field.GetPixel(x, y);
                if (Math.Min(color.R, Math.Min(color.G, color.B)) < 125) continue;
                for (int dx = 0; dx < 4; dx++)
                    for (int dy = 0; dy < 4; dy++)
                        enlarged.SetPixel(10 + x * 4 + dx, 10 + y * 4 + dy, Color.Black);
            }
        var text = (await Recognize(enlarged)).Text.Trim().Replace(" ", "");
        if (Environment.GetEnvironmentVariable("WORLDS_CONSOLE_TRACE") == "1")
            Console.Error.WriteLine($"Numeric field crop: {text}");
        return decimal.TryParse(NormalizeMinus(text).Replace('O', '0').Replace('o', '0'),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private static string NormalizeMinus(string text) => text.Replace('−', '-').Replace('–', '-').Replace('—', '-');

    private static PositionReading? FindTransform(Scan properties, string row)
    {
        var words = properties.Lines.SelectMany(line => line.Words).ToArray();
        var label = words.FirstOrDefault(word => Same(word.Text, row));
        if (label is null) return null;
        double centerY = label.BoundingRect.Y + label.BoundingRect.Height / 2;
        words = words.Where(word => Math.Abs(word.BoundingRect.Y + word.BoundingRect.Height / 2 - centerY) <= 9)
            .OrderBy(word => word.BoundingRect.X).ToArray();
        string rowText = string.Join(" ", words.Select(word => word.Text));
        if (Environment.GetEnvironmentVariable("WORLDS_CONSOLE_TRACE") == "1")
            Console.Error.WriteLine($"{row} row: {rowText}");
        const string number = @"(-?\s*\d+(?:\.\d+)?)";
        var fields = Regex.Match(NormalizeMinus(rowText),
            $@"^{row}\s+X\s*{number}\s+Y\s*{number}\s+Z\s*{number}\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!fields.Success) return null;
        var groups = fields.Groups.Cast<Group>().Skip(1).ToArray();
        var values = groups.Select(group => (decimal?)decimal.Parse(
            group.Value.Replace(" ", ""), CultureInfo.InvariantCulture)).ToArray();
        var points = new List<Point>(3);
        int offset = 0;
        foreach (var word in words)
        {
            if (groups.Any(group => group.Index + group.Length - 1 >= offset &&
                group.Index + group.Length - 1 < offset + word.Text.Length))
                points.Add(Center(word, properties));
            offset += word.Text.Length + 1;
        }
        return points.Count == 3 ? new PositionReading(values, points.ToArray()) : null;
    }

    private static bool Same(string a, string b) =>
        string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);

    private static Point Center(OcrWord word, Scan scan) => new(
        scan.Area.Left + (int)((word.BoundingRect.X + word.BoundingRect.Width / 2) / 2),
        scan.Area.Top + (int)((word.BoundingRect.Y + word.BoundingRect.Height / 2) / 2));

    private async Task<Scan> Read(Panel panel)
    {
        var window = WindowsInput.Bounds(handle);
        var paneWidth = Math.Min(390, window.Width / 2);
        var height = Math.Min(window.Height, 830);
        var area = panel switch
        {
            Panel.Left => new Rectangle(window.Left, window.Top + 63, paneWidth - 95, height - 63),
            Panel.Right => new Rectangle(window.Right - paneWidth, window.Top + 63, paneWidth, 280),
            _ => new Rectangle(window.Left, window.Top + 63, Math.Min(window.Width, 350), 36)
        };
        WindowsInput.ClearPointerFrom(handle, area);
        using var original = Capture(area);
        var selectedRows = new bool[area.Height];
        if (panel == Panel.Left)
        {
            int x = area.Width - 45;
            for (int y = 0; y < area.Height; y++)
            {
                var color = original.GetPixel(x, y);
                selectedRows[y] = color.B > 155 && color.G > 55 && color.B - color.G > 65 &&
                    color.G - color.R > 30;
            }
        }
        using var scaled = new Bitmap(original, area.Width * 2, area.Height * 2);
        var result = await Recognize(scaled);
        if (Environment.GetEnvironmentVariable("WORLDS_CONSOLE_TRACE") == "1")
            Console.Error.WriteLine($"{panel}: {string.Join(" | ", result.Lines.Select(line => line.Text))}");
        return new Scan(area, result.Lines, selectedRows);
    }

    private Bitmap Capture(Rectangle area)
    {
        if (!WindowsInput.Bounds(handle).Contains(area))
            throw new InvalidOperationException("The editor moved before the requested region could be read.");
        var image = new Bitmap(area.Width, area.Height);
        try
        {
            using var graphics = Graphics.FromImage(image);
            graphics.CopyFromScreen(area.Location, Point.Empty, area.Size);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private async Task<OcrResult> Recognize(Bitmap image)
    {
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        using var imageStream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(imageStream);
        writer.WriteBytes(png.ToArray());
        await writer.StoreAsync();
        writer.DetachStream();
        imageStream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(imageStream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        return await ocr.RecognizeAsync(bitmap);
    }

    private enum Panel { Left, Right, Toolbar }
    public sealed record PositionReading(decimal?[] Values, Point[] Fields);
    private sealed record HierarchyRow(string Name, Point Point, bool Selected, int Indent);
    private sealed record Scan(Rectangle Area, IReadOnlyList<OcrLine> Lines, bool[] SelectedRows);
    private sealed class ProcessList(Process[] items) : IDisposable
    {
        public Process[] Items { get; } = items;
        public void Dispose() { foreach (var process in Items) process.Dispose(); }
    }
}

static class WindowsInput
{
    public static FileStream AcquireDesktop()
    {
        var path = Path.Combine(Path.GetTempPath(), "WorldsConsole.desktop.lock");
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new InvalidOperationException("The WorldsConsole desktop lock is unavailable. Retry after the current call finishes.", error); }
    }

    public static void SetPerMonitorDpi() => SetProcessDpiAwarenessContext(new nint(-4));

    public static void Focus(nint handle)
    {
        if (IsIconic(handle))
            ShowWindow(handle, 9);
        SetForegroundWindow(handle);
        Thread.Sleep(250);
        RequireForeground(handle);
    }

    public static Rectangle Bounds(nint handle)
    {
        RequireForeground(handle);
        if (!GetWindowRect(handle, out var rect))
            throw new InvalidOperationException("Could not read editor window bounds.");
        var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (bounds.Width < 900 || bounds.Height < 500)
            throw new InvalidOperationException("The editor window must be at least 900 by 500 pixels.");
        return bounds;
    }

    public static void Click(nint handle, Point point)
    {
        if (!Bounds(handle).Contains(point) || !SetCursorPos(point.X, point.Y))
            throw new InvalidOperationException("Could not position the pointer inside the editor.");
        Thread.Sleep(150);
        RequireForeground(handle);
        if (GetAncestor(WindowFromPoint(point), 2) != handle)
            throw new InvalidOperationException("Another window is covering the click target.");
        mouse_event(0x0002, 0, 0, 0, 0);
        try { Thread.Sleep(180); }
        finally { mouse_event(0x0004, 0, 0, 0, 0); }
        Thread.Sleep(300);
    }

    public static void ClearPointerFrom(nint handle, Rectangle area)
    {
        if (GetCursorPos(out var cursor) && area.Contains(cursor))
        {
            var bounds = Bounds(handle);
            if (SetCursorPos(bounds.Left + bounds.Width / 2, bounds.Top + 20))
                Thread.Sleep(120);
        }
    }

    public static void Scroll(nint handle, Point point, int notches)
    {
        if (!Bounds(handle).Contains(point) || !SetCursorPos(point.X, point.Y))
            throw new InvalidOperationException("Could not position the pointer inside the editor.");
        Thread.Sleep(150);
        RequireForeground(handle);
        if (GetAncestor(WindowFromPoint(point), 2) != handle)
            throw new InvalidOperationException("Another window is covering the scroll target.");
        for (int step = 0; step < Math.Abs(notches); step++)
        {
            RequireForeground(handle);
            mouse_event(0x0800, 0, 0, unchecked((uint)(Math.Sign(notches) * 120)), 0);
            Thread.Sleep(60);
        }
        Thread.Sleep(300);
    }

    public static void ReplaceNumericText(nint handle, string value)
    {
        RequireForeground(handle);
        Key(0x11, false);
        try { Tap(0x41); }
        finally { Key(0x11, true); }
        Thread.Sleep(100);
        foreach (char character in value)
        {
            RequireForeground(handle);
            Tap(character switch { '-' => 0x6D, '.' => 0x6E, _ => (byte)character });
        }
        RequireForeground(handle);
        Tap(0x0D);
        Thread.Sleep(450);
    }

    public static void ReplaceEntityName(nint handle, string value)
    {
        RequireForeground(handle);
        Key(0x11, false);
        try { Tap(0x41); }
        finally { Key(0x11, true); }
        TypeAsciiName(handle, value);
        Tap(0x0D);
        Thread.Sleep(450);
    }

    public static void TypeAsciiName(nint handle, string value)
    {
        foreach (char character in value)
        {
            RequireForeground(handle);
            if (char.IsAsciiLetterUpper(character)) Key(0x10, false);
            try { Tap((byte)char.ToUpperInvariant(character)); }
            finally { if (char.IsAsciiLetterUpper(character)) Key(0x10, true); }
        }
    }

    public static void SetConsoleFilter(nint handle, string value)
    {
        RequireForeground(handle);
        Key(0x11, false);
        try { Tap(0x41); }
        finally { Key(0x11, true); }
        if (value.Length == 0) Tap(0x08);
        else TypeAsciiName(handle, value);
        Thread.Sleep(450);
    }


    public static void HoldKey(nint handle, byte key, int milliseconds)
    {
        RequireForeground(handle);
        Key(key, false);
        try { Thread.Sleep(milliseconds); }
        finally { Key(key, true); }
    }

    public static void Drag(nint handle, Point from, Point to)
    {
        var bounds = Bounds(handle);
        if (!bounds.Contains(from) || !bounds.Contains(to) || !SetCursorPos(from.X, from.Y))
            throw new InvalidOperationException("Drag points must be inside the editor.");
        Thread.Sleep(180);
        RequireForeground(handle);
        if (GetAncestor(WindowFromPoint(from), 2) != handle || GetAncestor(WindowFromPoint(to), 2) != handle)
            throw new InvalidOperationException("Another window covers the drag target.");
        mouse_event(0x0002, 0, 0, 0, 0);
        try
        {
            var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
            Thread.Sleep(180);
            for (int step = 1; step <= 24; step++)
            {
                RequireForeground(handle);
                int x = from.X + (to.X - from.X) * step / 24;
                int y = from.Y + (to.Y - from.Y) * step / 24;
                mouse_event(0xC001, (uint)((x - desktop.Left) * 65535L / (desktop.Width - 1)),
                    (uint)((y - desktop.Top) * 65535L / (desktop.Height - 1)), 0, 0);
                Thread.Sleep(30);
            }
            Thread.Sleep(250);
        }
        finally { mouse_event(0x0004, 0, 0, 0, 0); }
    }

    private static void Tap(byte key)
    {
        Key(key, false);
        Thread.Sleep(65);
        Key(key, true);
        Thread.Sleep(45);
    }

    private static void Key(byte key, bool release)
    {
        const uint extendedKey = 1, keyUp = 2;
        uint flags = release ? keyUp : 0;
        if (key == 0x2E) flags |= extendedKey; // Dedicated Delete uses an extended scan code.
        keybd_event(key, (byte)MapVirtualKey(key, 0), flags, 0);
    }

    private static void RequireForeground(nint handle)
    {
        if (GetForegroundWindow() != handle)
            throw new InvalidOperationException("Bring the Worlds editor to the foreground and retry.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint info);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint info);
}
