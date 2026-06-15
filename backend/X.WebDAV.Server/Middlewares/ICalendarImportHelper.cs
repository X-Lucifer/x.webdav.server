using System.Security.Cryptography;
using System.Text;

#nullable enable

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// CalDAV iCalendar 导入辅助。
///
/// 规则：
/// 1. 单个逻辑日历对象：保留目标文件名。
/// 2. 多个逻辑日历对象：按 ComponentType + UID 拆成多个 .ics 文件。
/// 3. 同 UID 的 recurrence 主事件和 recurrence exceptions 保留在同一个资源。
/// 4. VTIMEZONE 会复制到每个输出文件。
/// 5. VCALENDAR 顶层 METHOD 会移除，因为 CalDAV calendar object resource 不应包含 METHOD。
/// </summary>
public static class ICalendarImportHelper
{
    private static readonly HashSet<string> _supported_component_types = new(StringComparer.OrdinalIgnoreCase)
    {
        "VEVENT",
        "VTODO",
        "VJOURNAL"
    };

    public sealed record ImportResult(int Count, bool WasSplit, IReadOnlyList<string> WrittenFiles);

    private sealed record CalendarModel
    (
        List<string> CalendarProperties,
        List<List<string>> TimeZones,
        List<CalendarComponent> Components
    );

    private sealed record CalendarComponent(string Type, string Uid, List<string> Lines);

    public static bool IsICalendarFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".ics", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ical", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ifb", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<ImportResult> SaveAsync(
        string target_file_path,
        string content,
        CancellationToken cancellation_token = default
    )
    {
        if (string.IsNullOrWhiteSpace(target_file_path))
        {
            throw new ArgumentException("目标文件路径不能为空", nameof(target_file_path));
        }

        content ??= string.Empty;

        var model = Parse(content);

        // 非标准 iCalendar 或没有可拆分主组件：按普通文件保存，避免误删。
        if (model.Components.Count == 0)
        {
            EnsureParentDirectoryExists(target_file_path);
            await File.WriteAllTextAsync(
                                         target_file_path,
                                         NormalizeICalendarText(content),
                                         Encoding.UTF8,
                                         cancellation_token);

            return new ImportResult(1, false, [target_file_path]);
        }

        var groups = model.Components
                          .GroupBy(x => x.Type + "|" + x.Uid, StringComparer.OrdinalIgnoreCase)
                          .ToList();

        // 单个逻辑对象：保留原始文件名，但仍规范化 VCALENDAR，并移除 METHOD。
        if (groups.Count == 1)
        {
            var group = groups[0].ToList();
            var output = BuildCalendar(model.CalendarProperties, model.TimeZones, group);

            EnsureParentDirectoryExists(target_file_path);
            await File.WriteAllTextAsync(target_file_path, output, Encoding.UTF8, cancellation_token);

            return new ImportResult(1, false, [target_file_path]);
        }

        var dir = Path.GetDirectoryName(target_file_path);
        if (string.IsNullOrWhiteSpace(dir))
        {
            throw new InvalidOperationException("目标文件路径没有父目录");
        }

        Directory.CreateDirectory(dir);

        var written_files = new List<string>();

        foreach (var group in groups)
        {
            var items = group.ToList();
            var first = items[0];

            var file_name = CreateFileName(first.Type, first.Uid);
            var file_path = Path.Combine(dir, file_name);

            var output = BuildCalendar(model.CalendarProperties, model.TimeZones, items);
            await File.WriteAllTextAsync(file_path, output, Encoding.UTF8, cancellation_token);

            written_files.Add(file_path);
        }

        // 多对象导入后删除原始聚合 .ics。
        if (File.Exists(target_file_path)
         && !written_files.Contains(target_file_path, StringComparer.OrdinalIgnoreCase))
        {
            File.Delete(target_file_path);
        }

        return new ImportResult(written_files.Count, true, written_files);
    }

    private static CalendarModel Parse(string content)
    {
        var lines = UnfoldLines(content)
                    .Select(x => x.TrimEnd('\r'))
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToList();

        var calendar_properties = new List<string>();
        var timezones = new List<List<string>>();
        var components = new List<CalendarComponent>();

        var in_calendar = false;
        List<string>? current_component = null;
        string? current_component_type = null;
        var depth = 0;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');

            if (IsBegin(line, "VCALENDAR"))
            {
                in_calendar = true;
                continue;
            }

            if (IsEnd(line, "VCALENDAR"))
            {
                break;
            }

            if (!in_calendar)
            {
                continue;
            }

            if (current_component == null)
            {
                if (TryGetBeginName(line, out var begin_name))
                {
                    current_component_type = begin_name;
                    current_component = [line];
                    depth = 1;
                    continue;
                }

                // CalDAV calendar object resource 不应包含 METHOD。
                if (IsPropertyLine(line, "METHOD"))
                {
                    continue;
                }

                calendar_properties.Add(line);
                continue;
            }

            current_component.Add(line);

            if (TryGetBeginName(line, out _))
            {
                depth++;
                continue;
            }

            if (TryGetEndName(line, out _))
            {
                depth--;

                if (depth != 0)
                {
                    continue;
                }

                var type = current_component_type ?? string.Empty;

                if (type.Equals("VTIMEZONE", StringComparison.OrdinalIgnoreCase))
                {
                    timezones.Add(current_component);
                }
                else if (_supported_component_types.Contains(type))
                {
                    var uid = ExtractUid(current_component);
                    if (string.IsNullOrWhiteSpace(uid))
                    {
                        uid = CreateDeterministicUid(type, current_component);
                        current_component = SetUid(current_component, uid);
                    }

                    components.Add(new CalendarComponent(type.ToUpperInvariant(), uid, current_component));
                }

                current_component = null;
                current_component_type = null;
            }
        }

        EnsureCalendarDefaults(calendar_properties);

        return new CalendarModel(calendar_properties, timezones, components);
    }

    private static string BuildCalendar(
        List<string> calendar_properties,
        List<List<string>> timezones,
        List<CalendarComponent> components
    )
    {
        var sb = new StringBuilder();

        sb.AppendLine("BEGIN:VCALENDAR");

        var props = calendar_properties
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Where(x => !IsPropertyLine(x, "METHOD"))
                    .ToList();

        EnsureCalendarDefaults(props);

        foreach (var prop in props)
        {
            sb.AppendLine(prop);
        }

        foreach (var timezone in timezones)
        {
            foreach (var line in timezone)
            {
                sb.AppendLine(line);
            }
        }

        foreach (var component in components)
        {
            foreach (var line in component.Lines)
            {
                sb.AppendLine(line);
            }
        }

        sb.AppendLine("END:VCALENDAR");

        return NormalizeICalendarText(sb.ToString());
    }

    private static void EnsureCalendarDefaults(List<string> properties)
    {
        if (!properties.Any(x => IsPropertyLine(x, "VERSION")))
        {
            properties.Insert(0, "VERSION:2.0");
        }

        if (!properties.Any(x => IsPropertyLine(x, "PRODID")))
        {
            properties.Insert(0, "PRODID:-//X.WebDAV.Server//CalDAV//EN");
        }

        if (!properties.Any(x => IsPropertyLine(x, "CALSCALE")))
        {
            properties.Add("CALSCALE:GREGORIAN");
        }
    }

    private static string? ExtractUid(List<string> component_lines)
    {
        var depth = 0;

        foreach (var line in component_lines)
        {
            if (TryGetBeginName(line, out _))
            {
                depth++;
                continue;
            }

            if (TryGetEndName(line, out _))
            {
                depth--;
                continue;
            }

            if (depth == 1 && IsPropertyLine(line, "UID"))
            {
                var colon = line.IndexOf(':');
                if (colon < 0)
                {
                    continue;
                }

                var uid = line[(colon + 1)..].Trim();
                return string.IsNullOrWhiteSpace(uid) ? null : uid;
            }
        }

        return null;
    }

    private static List<string> SetUid(List<string> component_lines, string uid)
    {
        var result = new List<string>(component_lines.Count + 1);
        var depth = 0;
        var uid_written = false;

        foreach (var line in component_lines)
        {
            result.Add(line);

            if (TryGetBeginName(line, out _))
            {
                depth++;

                if (depth == 1 && !uid_written)
                {
                    result.Add("UID:" + uid);
                    uid_written = true;
                }

                continue;
            }

            if (TryGetEndName(line, out _))
            {
                depth--;
            }
        }

        return result;
    }

    private static IEnumerable<string> UnfoldLines(string value)
    {
        var text = NormalizeText(value);
        using var reader = new StringReader(text);

        string? line;
        var current = new StringBuilder();

        while ((line = reader.ReadLine()) != null)
        {
            line = line.TrimEnd('\r');

            if (line.StartsWith(' ') || line.StartsWith('\t'))
            {
                if (current.Length > 0)
                {
                    current.Append(line[1..]);
                }

                continue;
            }

            if (current.Length > 0)
            {
                yield return current.ToString();
            }

            current.Clear();
            current.Append(line);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static string NormalizeText(string value)
    {
        return value
               .Replace("\r\n", "\n")
               .Replace('\r', '\n');
    }

    private static string NormalizeICalendarText(string value)
    {
        var normalized = NormalizeText(value).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        return normalized.Replace("\n", "\r\n") + "\r\n";
    }

    private static bool TryGetBeginName(string line, out string name)
    {
        const string prefix = "BEGIN:";
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            name = line[prefix.Length..].Trim().ToUpperInvariant();
            return !string.IsNullOrWhiteSpace(name);
        }

        name = string.Empty;
        return false;
    }

    private static bool TryGetEndName(string line, out string name)
    {
        const string prefix = "END:";
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            name = line[prefix.Length..].Trim().ToUpperInvariant();
            return !string.IsNullOrWhiteSpace(name);
        }

        name = string.Empty;
        return false;
    }

    private static bool IsBegin(string line, string name)
    {
        return line.Equals("BEGIN:" + name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEnd(string line, string name)
    {
        return line.Equals("END:" + name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPropertyLine(string line, string property_name)
    {
        var colon = line.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        var left = line[..colon];
        var semicolon = left.IndexOf(';');
        var name = semicolon >= 0 ? left[..semicolon] : left;

        return name.Equals(property_name, StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateDeterministicUid(string component_type, List<string> component_lines)
    {
        var raw = component_type + "|" + string.Join("\n", component_lines);
        return "x-webdav-" + Sha256Hex(raw)[..32];
    }

    private static string CreateFileName(string component_type, string uid)
    {
        return Sha256Hex(component_type.ToUpperInvariant() + "|" + uid)[..32] + ".ics";
    }

    private static string Sha256Hex(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void EnsureParentDirectoryExists(string file_path)
    {
        var parent = Path.GetDirectoryName(file_path);
        if (!string.IsNullOrWhiteSpace(parent) && !Directory.Exists(parent))
        {
            Directory.CreateDirectory(parent);
        }
    }
}