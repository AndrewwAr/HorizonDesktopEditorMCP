using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Media.Ocr;

sealed partial class EditorWindow
{
    public async Task<string> CreateTriggerZone()
        => await PlaceBuildEntity("Interactions", 24, "Trigger");

    public async Task<string> CreatePrimitive(string shape, string name)
    {
        await RequireNewName(name);
        var existing = shape switch
        {
            "box" => await PlaceBuildEntity("Shapes", -12, "PrimitivesCube", "Cube", "Box"),
            "sphere" => await PlaceBuildEntity("Shapes", -37, "PrimitivesSphere", "Sphere"),
            _ => throw new InvalidOperationException("Use box or sphere.")
        };
        return await RenameEntity(existing, name);
    }

    private async Task RequireNewName(string name)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9]{2,31}\z"))
            throw new InvalidOperationException("Use a name of 3 to 32 ASCII letters or digits, beginning with a letter.");
        if (HierarchyRows(await GetHierarchy()).Any(row => SamePropertyName(row.Name, name)))
            throw new InvalidOperationException($"An entity named '{name}' already exists.");
    }

    public async Task<string> RenameEntity(string existing, string name)
    {
        await RequireNewName(name);
        await SelectEntity(existing);
        var scan = await Read(Panel.Right);
        if (!MatchesProperties(scan, existing) && scan.Lines.Any(line => Same(line.Text, "Properties")))
        {
            var panel = RightRegion(WindowsInput.Bounds(handle));
            WindowsInput.Scroll(handle, new Point(panel.Left + panel.Width / 2, panel.Top + panel.Height / 2), 10);
        }
        for (int attempt = 0; attempt < 5 && !MatchesProperties(scan, existing); attempt++)
        {
            await Task.Delay(200);
            scan = await Read(Panel.Right);
        }
        if (!MatchesProperties(scan, existing))
            throw new InvalidOperationException("The Properties name field was not verified.");
        var label = scan.Lines.Single(line => SamePropertyName(line.Text, existing));
        WindowsInput.Click(handle, Center(label.Words[0], scan));
        WindowsInput.ReplaceEntityName(handle, name);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (HierarchyRows(await Read(Panel.Left)).Any(row => row.Selected && SamePropertyName(row.Name, name)) &&
                MatchesProperties(await Read(Panel.Right), name))
                return name;
            await Task.Delay(260);
        }
        throw new InvalidOperationException($"Could not verify the rename to '{name}'. Inspect the selected entity before retrying.");
    }

    public async Task<object> SetPositionVector(string name, decimal[] target)
    {
        await SelectEntity(name);
        var position = await ReadPosition(name, allowPartial: true);
        for (int axis = 0; axis < 3; axis++)
        {
            if (position.Values[axis] == target[axis]) continue;
            WindowsInput.Click(handle, position.Fields[axis]);
            WindowsInput.ReplaceNumericText(handle, target[axis].ToString("0.##", CultureInfo.InvariantCulture));
            position = await ReadPosition(name, allowPartial: true);
        }
        if (target.Where((value, axis) => position.Values[axis] != value).Any())
            throw new InvalidOperationException($"Position readback for '{name}' differed from the request. Check Properties before retrying.");
        return Vector(position.Values);
    }

    private async Task<string> PlaceBuildEntity(string group, int iconOffset, params string[] expectedNames)
    {
        var before = HierarchyRows(await GetHierarchy());
        var bounds = WindowsInput.Bounds(handle);
        if (bounds.Width < 1200 || bounds.Height < 750)
            throw new InvalidOperationException("Enlarge the editor to keep the Build toolbar and drop point visible.");
        WindowsInput.ClearPointerFrom(handle, new Rectangle(bounds.Left, bounds.Top + 65, 1050, 55));
        var toolbarRegion = new Rectangle(bounds.Left, bounds.Top + 96, 680, 25);
        var toolbar = await ReadRegion(toolbarRegion);
        if (!toolbar.Lines.SelectMany(line => line.Words).Any(word => Same(word.Text, "Interactions")))
        {
            await ClickLabel(new Rectangle(bounds.Left, bounds.Top + 28, 330, 37), "Build");
            await Task.Delay(260);
            toolbar = await ReadRegion(toolbarRegion);
        }
        var colliders = FindLabel(toolbar, "Colliders");
        var landmark = group == "Shapes"
            ? new Point(colliders.X - 92, colliders.Y)
            : FindLabel(toolbar, group);
        var tile = new Point(landmark.X + iconOffset, bounds.Top + 82);
        var drop = new Point(bounds.Left + bounds.Width * 30 / 100, bounds.Top + bounds.Height * 29 / 100);
        WindowsInput.Drag(handle, tile, drop);

        for (int attempt = 0; attempt < 8; attempt++)
        {
            var hierarchy = HierarchyRows(await Read(Panel.Left));
            var placed = hierarchy.Where(row => row.Selected &&
                expectedNames.Any(expected => row.Name.StartsWith(expected, StringComparison.OrdinalIgnoreCase)) &&
                hierarchy.Count(candidate => Same(candidate.Name, row.Name)) >
                    before.Count(candidate => Same(candidate.Name, row.Name))).ToArray();
            var properties = await Read(Panel.Right);
            if (placed.Length == 1 && MatchesProperties(properties, placed[0].Name))
                return placed[0].Name;
            if (placed.Length == 1 && group == "Shapes" &&
                hierarchy.Count(candidate => Same(candidate.Name, placed[0].Name)) == 1)
                return placed[0].Name;
            await Task.Delay(250);
        }
        throw new InvalidOperationException($"The Build action did not verify a new {string.Join("/", expectedNames)}. Inspect the draft before retrying.");
    }

    public async Task<object> ConfigureTriggerZone(string name, string component, string axisName, string input)
    {
        string row = component switch
        {
            "position" => "Position",
            "scale" => "Scale",
            _ => throw new InvalidOperationException("Use position or scale.")
        };
        int axis = Array.IndexOf(new[] { "x", "y", "z" }, axisName);
        if (axis < 0 || !decimal.TryParse(input, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) || decimal.Round(value, 2) != value ||
            Math.Abs(value) > 10000 || (component == "scale" && value <= 0))
            throw new InvalidOperationException("Use a valid axis and a two-decimal coordinate, or a positive scale.");

        await SelectEntity(name);
        var bounds = WindowsInput.Bounds(handle);
        var properties = await ReadRegion(RightRegion(bounds));
        if (!MatchesProperties(properties, name) ||
            !properties.Lines.Any(line => line.Text.Contains("Trigger On", StringComparison.OrdinalIgnoreCase) ||
                line.Text.Contains("Triggered by", StringComparison.OrdinalIgnoreCase) ||
                line.Text.Contains("Trigger Type", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Could not verify Trigger Zone controls in Properties.");
        var before = await ReadPosition(name, row);
        var after = await SetTransformAxis(name, row, before, axis, value);
        return new { component, axis = axisName, previous = Vector(before.Values), current = Vector(after.Values) };
    }

    public async Task<object> AttachScript(string entity, string script)
    {
        await SelectEntity(entity);
        var bounds = WindowsInput.Bounds(handle);
        var region = RightRegion(bounds);
        if (!MatchesProperties(await ReadPropertiesHeader(entity, bounds), entity))
            throw new InvalidOperationException("Could not verify the selected entity in Properties.");
        var properties = await ReadRegion(region);
        if (!properties.Lines.Any(line => Same(line.Text, "Attach script")) && !HasScript(properties, script))
        {
            WindowsInput.Click(handle, FindLabel(properties, "Collapse all"));
            await Task.Delay(250);
            properties = await ReadRegion(region);
        }
        if (HasScript(properties, script)) return new { script, alreadyAttached = true };
        var attach = FindLabel(properties, "Attach script");
        WindowsInput.Click(handle, attach);

        var pickerRegion = Rectangle.FromLTRB(bounds.Left + bounds.Width / 2,
            bounds.Top + 138, bounds.Right - 7, bounds.Bottom - 8);
        Point? entry = null;
        bool searched = false;
        for (int attempt = 0; attempt < 13; attempt++)
        {
            var picker = await ReadRegion(pickerRegion);
            // The Properties name remains visible underneath the picker. Match component rows only.
            var entries = picker.Lines.Where(line => line.Text.Contains(':')).SelectMany(line => line.Words).Where(word =>
                Same(word.Text, script) || word.Text.StartsWith(script + ":", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length > 1)
                throw new InvalidOperationException($"Several visible entries match '{script}'. Pass the full Script:Component name.");
            if (entries.Length == 1)
            {
                entry = Center(entries[0], picker);
                break;
            }
            if (!searched && Regex.IsMatch(script, @"\A[A-Za-z0-9]+\z") &&
                picker.Lines.Count(line => line.Text.Contains(':')) >= 3)
            {
                // Search by prefix, then identify the full script name in the result row.
                WindowsInput.TypeAsciiName(handle, script[..Math.Min(script.Length, 9)]);
                searched = true;
            }
            await Task.Delay(200);
        }
        if (entry is not Point match)
            throw new InvalidOperationException($"The '{script}' component was not visible in the script picker.");
        WindowsInput.Click(handle, match);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            properties = await ReadRegion(region);
            if (HasScript(properties, script) &&
                HierarchyRows(await Read(Panel.Left)).Any(row => row.Selected && SamePropertyName(row.Name, entity)))
                return new { script, alreadyAttached = false };
            await Task.Delay(250);
        }
        throw new InvalidOperationException("Could not verify the attachment in Properties. Inspect the entity before retrying.");
    }

    public async Task RemoveMotionObserver(string observer, bool allowUnattached)
    {
        if (!Regex.IsMatch(observer, @"\AWatcher[acefghkmnprstuvw]{8}\z"))
            throw new InvalidOperationException("Pass the generated motion observer name.");

        await SelectEntity(observer);
        var rows = HierarchyRows(await GetHierarchy());
        int index = Array.FindIndex(rows, row => row.Selected && SamePropertyName(row.Name, observer));
        if (index < 0 || (index + 1 < rows.Length && rows[index + 1].Indent > rows[index].Indent + 4))
            throw new InvalidOperationException("The observer selection changed or the observer has visible children.");
        var bounds = WindowsInput.Bounds(handle);
        var region = RightRegion(bounds);
        var header = await ReadPropertiesHeader(observer, bounds);
        var properties = await ReadRegion(region);
        if (allowUnattached && !HasScript(properties, observer) &&
            !properties.Lines.Any(line => Same(line.Text, "Attach script")))
        {
            WindowsInput.Click(handle, FindLabel(properties, "Collapse all"));
            properties = await ReadRegion(region);
        }
        bool hasObserverScript = HasScript(properties, observer);
        bool attachmentSectionEmpty = properties.Lines.Any(line => Same(line.Text, "Attach script")) &&
            !properties.Lines.Any(line => line.Text.Contains(':'));
        if (!MatchesProperties(header, observer) ||
            (!hasObserverScript && !(allowUnattached && attachmentSectionEmpty)))
            throw new InvalidOperationException("Could not verify the generated observer's script on the selected entity.");

        string[] anchors = rows.Where((_, rowIndex) => rowIndex != index).Select(row => row.Name).ToArray();
        WindowsInput.HoldKey(handle, 0x2E, 100);
        for (int attempt = 0; attempt < 6; attempt++)
        {
            var after = HierarchyRows(await Read(Panel.Left));
            if (after.Any(row => anchors.Contains(row.Name)) && !after.Any(row => SamePropertyName(row.Name, observer)))
                return;
            await Task.Delay(250);
        }
        throw new InvalidOperationException("Could not verify that the generated observer was removed from Hierarchy.");
    }

    private async Task<Scan> ReadPropertiesHeader(string entity, Rectangle bounds)
    {
        var scan = await Read(Panel.Right);
        if (MatchesProperties(scan, entity) || !scan.Lines.Any(line => Same(line.Text, "Properties"))) return scan;

        WindowsInput.Scroll(handle, new Point(bounds.Right - 192, bounds.Top + bounds.Height * 51 / 100), 10);
        scan = await Read(Panel.Right);
        if (MatchesProperties(scan, entity)) return scan;

        // Properties can keep its previous scroll position after a different Hierarchy row is selected.
        var track = Rectangle.FromLTRB(bounds.Right - 20, bounds.Top + 160, bounds.Right - 7, bounds.Bottom - 9);
        using var pixels = Capture(track);
        for (int x = 2; x < track.Width - 2; x++)
        {
            int first = -1;
            for (int y = 0; y <= track.Height; y++)
            {
                var color = y == track.Height ? Color.Empty : pixels.GetPixel(x, y);
                if (color.R is >= 45 and <= 105 && color.G >= 56 && color.B - color.R is >= 12 and <= 45)
                {
                    if (first < 0) first = y;
                    continue;
                }
                if (first > 15 && y - first >= 45)
                {
                    WindowsInput.Drag(handle, new Point(track.Left + x, track.Top + (first + y) / 2),
                        new Point(track.Left + x, track.Top + 2));
                    return await Read(Panel.Right);
                }
                first = -1;
            }
        }
        return scan;
    }

    public async Task<string> SetMotion(string entity, string motion)
    {
        var label = motion switch
        {
            "none" => "None",
            "animated" => "Animated",
            "interactive" => "Interactive",
            _ => throw new InvalidOperationException("Use none, animated, or interactive.")
        };
        await SelectEntity(entity);
        var bounds = WindowsInput.Bounds(handle);
        if (!MatchesProperties(await Read(Panel.Right), entity))
            throw new InvalidOperationException("Could not verify the entity before changing Motion.");
        var area = RightRegion(bounds);
        var properties = await ReadRegion(area);
        if (!properties.Lines.SelectMany(line => line.Words).Any(word => Same(word.Text, "Motion")))
        {
            WindowsInput.Click(handle, FindLabel(properties, "Behavior"));
            await Task.Delay(220);
            properties = await ReadRegion(area);
        }
        if (HasPropertyValue(properties, "Motion", label)) return label;
        var row = FindLabel(properties, "Motion");
        WindowsInput.Click(handle, new Point(bounds.Right - 35, row.Y));
        Point? option = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var menu = await ReadRegion(new Rectangle(bounds.Right - 225, Math.Max(bounds.Top + 64, row.Y - 140),
                214, Math.Min(240, bounds.Bottom - row.Y + 130)));
            var options = menu.Lines.SelectMany(line => line.Words)
                .Where(word => Same(word.Text, label)).ToArray();
            if (options.Length == 1)
            {
                option = Center(options[0], menu);
                break;
            }
            await Task.Delay(240);
        }
        if (option is not Point point)
            throw new InvalidOperationException($"Could not identify the '{label}' Motion option.");
        WindowsInput.Click(handle, point);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (HasPropertyValue(await ReadRegion(area), "Motion", label)) return label;
            await Task.Delay(240);
        }
        throw new InvalidOperationException($"The '{label}' Motion setting could not be verified.");
    }

    private static bool HasPropertyValue(Scan scan, string label, string value)
    {
        var words = scan.Lines.SelectMany(line => line.Words).ToArray();
        var field = words.FirstOrDefault(word => Same(word.Text, label));
        if (field is null) return false;
        var point = Center(field, scan);
        return words.Any(word => Same(word.Text, value) && Math.Abs(Center(word, scan).Y - point.Y) <= 5);
    }

    private static bool HasScript(Scan scan, string script) => scan.Lines.SelectMany(line => line.Words).Any(word =>
        word.Text.StartsWith(script + ":", StringComparison.OrdinalIgnoreCase) ||
        (Same(word.Text, script) && Center(word, scan).Y >= scan.Area.Top + PropertiesNameRegionHeight));

    public async Task<object> SetPreview(bool start)
    {
        var bounds = WindowsInput.Bounds(handle);
        var controls = await PreviewControls(bounds);
        bool before = PreviewRunning(controls);
        if (before != start)
            WindowsInput.HoldKey(handle, 0x74, 140); // F5 toggles Preview even when it owns the mouse.
        for (int attempt = 0; attempt < 24; attempt++)
        {
            if (PreviewRunning(await PreviewControls(WindowsInput.Bounds(handle))) == start)
                return new { running = start, changed = before != start, source = "editor Play/Stop controls" };
            await Task.Delay(350);
        }
        throw new InvalidOperationException("Could not verify the requested Preview state from the Play/Stop controls.");
    }

    public async Task<object> SetWorldSimulation(bool enabled)
    {
        var bounds = WindowsInput.Bounds(handle);
        if (PreviewRunning(await PreviewControls(bounds)))
            throw new InvalidOperationException("Stop Preview before toggling editor-only simulation.");
        var toolbar = await ReadRegion(new Rectangle(bounds.Right - 430, bounds.Top + 30, 424, 32));
        var publish = FindLabel(toolbar, "Publish");
        var point = new Point(publish.X - 298, bounds.Top + 46);
        var icon = new Rectangle(point.X - 13, point.Y - 10, 26, 20);
        bool IsOn()
        {
            WindowsInput.ClearPointerFrom(handle, icon);
            using var pixels = Capture(icon);
            var color = pixels.GetPixel(5, 5);
            return color.B > 160 && color.B - color.G > 65 && color.G - color.R > 35;
        }

        bool before = IsOn();
        if (before != enabled) WindowsInput.Click(handle, point);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            if (IsOn() == enabled)
                return new { enabled, changed = before != enabled, source = "world simulation toolbar indicator" };
            await Task.Delay(350);
        }
        throw new InvalidOperationException("Could not verify the world simulation indicator.");
    }

    public string CaptureViewport()
    {
        var bounds = WindowsInput.Bounds(handle);
        var region = Rectangle.FromLTRB(bounds.Left + 315, bounds.Top + 173,
            bounds.Right - 315, bounds.Top + bounds.Height * 69 / 100);
        WindowsInput.ClearPointerFrom(handle, region);
        using var frame = Capture(region);
        using var stream = new MemoryStream();
        frame.Save(stream, ImageFormat.Png);
        return Convert.ToBase64String(stream.ToArray());
    }

    public async Task<object> MoveInPreview(string direction, string duration)
    {
        byte key = direction switch
        {
            "forward" => 0x57, "backward" => 0x53, "left" => 0x41, "right" => 0x44,
            _ => throw new InvalidOperationException("Use forward, backward, left, or right.")
        };
        if (!int.TryParse(duration, out int milliseconds) || milliseconds is < 100 or > 4000)
            throw new InvalidOperationException("Use 100 to 4000 milliseconds.");
        if (!PreviewRunning(await PreviewControls(WindowsInput.Bounds(handle))))
            throw new InvalidOperationException("The editor is not in a verified Preview session.");
        WindowsInput.HoldKey(handle, key, milliseconds);
        return new { direction, milliseconds, inputSent = true };
    }

    public static object ReadApproachEvents(string cursor)
    {
        if (!long.TryParse(cursor, out long offset) || offset < 0)
            throw new InvalidOperationException("Pass a nonnegative log byte cursor.");
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "LocalLow", "Meta", "Horizon Worlds", "Player.log");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long end = file.Length;
        if (offset == 0)
            return new { nextByte = end, events = Array.Empty<string>() };
        if (offset > end || end - offset > 1048576)
            throw new InvalidOperationException("The log was reset or the cursor is too old. Start a new capture with zero.");
        file.Position = offset;
        byte[] buffer = new byte[end - offset];
        file.ReadExactly(buffer);
        int lastNewline = Array.LastIndexOf(buffer, (byte)'\n');
        if (lastNewline < 0)
            return new { nextByte = offset, events = Array.Empty<string>() };
        var events = Encoding.UTF8.GetString(buffer, 0, lastNewline + 1).Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Contains("[MCP_APPROACH]", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf("[MCP_APPROACH]", StringComparison.Ordinal) + "[MCP_APPROACH]".Length)..].Trim())
            .Where(message => message is "listening" or "player entered" or "player exited").ToArray();
        return new { nextByte = offset + lastNewline + 1, events };
    }

    private async Task<(Point Play, Point Stop)> PreviewControls(Rectangle window)
    {
        var toolbar = await ReadRegion(new Rectangle(window.Left + 58, window.Top + 64, 150, 34));
        if (toolbar.Lines.Any(line => line.Text.Contains("Preview device", StringComparison.OrdinalIgnoreCase)))
            return (new Point(window.Left + 16, window.Top + 82), new Point(window.Left + 40, window.Top + 82));
        return (new Point(window.Left + window.Width / 2 - 39, window.Top + 46),
            new Point(window.Left + window.Width / 2 - 15, window.Top + 46));
    }

    private bool PreviewRunning((Point Play, Point Stop) controls)
    {
        var region = new Rectangle(controls.Play.X - 8, controls.Play.Y - 8, 42, 17);
        WindowsInput.ClearPointerFrom(handle, region);
        using var screenshot = Capture(region);
        int play = IconBrightness(screenshot, 8);
        int stop = IconBrightness(screenshot, 32);
        if (Math.Max(play, stop) < 120 || Math.Abs(play - stop) < 24)
            throw new InvalidOperationException("The expected Play/Stop toolbar could not be identified.");
        return stop > play;
    }

    private static int IconBrightness(Bitmap image, int center)
    {
        int brightest = 0;
        for (int x = center - 4; x <= center + 4; x++)
            for (int y = 4; y <= 12; y++)
            {
                var color = image.GetPixel(x, y);
                brightest = Math.Max(brightest, Math.Min(color.R, Math.Min(color.G, color.B)));
            }
        return brightest;
    }

    private static Rectangle RightRegion(Rectangle bounds) =>
        new(bounds.Right - Math.Min(390, bounds.Width / 2), bounds.Top + 63,
            Math.Min(390, bounds.Width / 2), bounds.Height - 69);

    private async Task ClickLabel(Rectangle area, string label)
    {
        WindowsInput.Click(handle, FindLabel(await ReadRegion(area), label));
    }

    private static Point FindLabel(Scan scan, string label)
    {
        var expected = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = new List<Point>();
        foreach (var line in scan.Lines)
            for (int index = 0; index + expected.Length <= line.Words.Count; index++)
                if (expected.Select((word, offset) => Same(line.Words[index + offset].Text, word)).All(match => match))
                {
                    var first = Center(line.Words[index], scan);
                    var last = Center(line.Words[index + expected.Length - 1], scan);
                    matches.Add(new Point((first.X + last.X) / 2, first.Y));
                }
        if (matches.Count != 1)
            throw new InvalidOperationException($"Expected one visible '{label}' control, found {matches.Count}.");
        return matches[0];
    }

    private async Task<Scan> ReadRegion(Rectangle area)
    {
        WindowsInput.ClearPointerFrom(handle, area);
        using var original = Capture(area);
        using var scaled = new Bitmap(original, area.Width * 2, area.Height * 2);
        var result = await Recognize(scaled);
        if (Environment.GetEnvironmentVariable("WORLDS_CONSOLE_TRACE") == "1")
            Console.Error.WriteLine(string.Join(" | ", result.Lines.Select(line => line.Text)));
        return new Scan(area, result.Lines, []);
    }
}
