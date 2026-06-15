using System.Security.Cryptography;
using System.Text;

#nullable enable

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// CardDAV vCard 导入辅助。
///
/// 规则：
/// 1. 单个 vCard：保留目标文件名，只补 UID。
/// 2. 多个 vCard：拆成多个单联系人 .vcf 文件。
/// 3. 多联系人导入后，删除原始聚合 .vcf 文件。
/// 4. 拆分后的文件名使用 UID 的 SHA256 hash。
/// </summary>
public static class VCardImportHelper
{
    public sealed record ImportResult(int Count, bool WasSplit, IReadOnlyList<string> WrittenFiles);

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

        var cards = SplitVCardObjects(content)
                    .Select(NormalizeVCard)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToList();

        // 没有解析到标准 BEGIN:VCARD/END:VCARD 时，按普通文件写入。
        // 这样可以避免误删用户上传的非标准文件。
        if (cards.Count == 0)
        {
            EnsureParentDirectoryExists(target_file_path);
            await File.WriteAllTextAsync(target_file_path, NormalizeText(content), Encoding.UTF8, cancellation_token);
            return new ImportResult(1, false, [target_file_path]);
        }

        // 单联系人：保留原始目标文件名，只补 UID。
        if (cards.Count == 1)
        {
            var card = EnsureUid(cards[0], CreateDeterministicUid(cards[0]));
            EnsureParentDirectoryExists(target_file_path);
            await File.WriteAllTextAsync(target_file_path, card, Encoding.UTF8, cancellation_token);
            return new ImportResult(1, false, [target_file_path]);
        }

        // 多联系人：按 CardDAV 资源模型拆分成多个单联系人文件。
        var dir = Path.GetDirectoryName(target_file_path);
        if (string.IsNullOrWhiteSpace(dir))
        {
            throw new InvalidOperationException("目标文件路径没有父目录");
        }

        Directory.CreateDirectory(dir);

        var written_files = new List<string>();
        var seen_uids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            var uid = ExtractUid(card);

            if (string.IsNullOrWhiteSpace(uid))
            {
                uid = CreateDeterministicUid(card);
                card = EnsureUid(card, uid);
            }

            // 同一个导入文件里如果出现重复 UID，CardDAV 层面也是非法的。
            // 这里自动改成唯一 UID，避免同一 addressbook collection 内 UID 冲突。
            if (!seen_uids.Add(uid))
            {
                uid = CreateDeterministicUid(card + "|" + i.ToString());
                card = SetUid(card, uid);
                seen_uids.Add(uid);
            }

            var file_name = CreateFileName(uid);
            var file_path = Path.Combine(dir, file_name);

            await File.WriteAllTextAsync(file_path, card, Encoding.UTF8, cancellation_token);
            written_files.Add(file_path);
        }

        // 删除原始聚合文件。
        // 注意：UploadFile 逻辑不会先保存原始文件；WriteFileContent 场景可能已有旧文件。
        if (File.Exists(target_file_path)
         && !written_files.Contains(target_file_path, StringComparer.OrdinalIgnoreCase))
        {
            File.Delete(target_file_path);
        }

        return new ImportResult(written_files.Count, true, written_files);
    }

    public static bool IsVCardFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".vcf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".vcard", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SplitVCardObjects(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            yield break;
        }

        using var reader = new StringReader(NormalizeText(content));
        StringBuilder? current = null;

        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                current = new StringBuilder();
                current.AppendLine(line);
                continue;
            }

            if (current == null)
            {
                continue;
            }

            current.AppendLine(line);

            if (line.StartsWith("END:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                yield return current.ToString();
                current = null;
            }
        }
    }

    private static string NormalizeText(string value)
    {
        return value
               .Replace("\r\n", "\n")
               .Replace('\r', '\n');
    }

    private static string NormalizeVCard(string value)
    {
        var normalized = NormalizeText(value).Trim();

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        return normalized.Replace("\n", "\r\n") + "\r\n";
    }

    private static string EnsureUid(string card, string uid)
    {
        if (!string.IsNullOrWhiteSpace(ExtractUid(card)))
        {
            return card;
        }

        var marker = "END:VCARD";
        var index = card.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);

        if (index < 0)
        {
            var text = card.TrimEnd('\r', '\n');
            return text + "\r\nUID:" + uid + "\r\nEND:VCARD\r\n";
        }

        return card.Insert(index, "UID:" + uid + "\r\n");
    }

    private static string SetUid(string card, string uid)
    {
        var text = NormalizeText(card);
        var lines = text.Split('\n').ToList();

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (!IsPropertyLine(line, "UID"))
            {
                continue;
            }

            lines[i] = "UID:" + uid;
            return NormalizeVCard(string.Join('\n', lines));
        }

        return EnsureUid(card, uid);
    }

    private static string? ExtractUid(string card)
    {
        var unfolded = UnfoldLines(card);
        using var reader = new StringReader(unfolded);

        while (reader.ReadLine() is { } line)
        {
            line = line.TrimEnd('\r');

            if (!IsPropertyLine(line, "UID"))
            {
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var uid = line[(colon + 1)..].Trim();
            return string.IsNullOrWhiteSpace(uid) ? null : uid;
        }

        return null;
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

    private static string UnfoldLines(string value)
    {
        var text = NormalizeText(value);
        var lines = text.Split('\n');
        var sb = new StringBuilder();

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');

            if (line.StartsWith(' ') || line.StartsWith('\t'))
            {
                sb.Append(line[1..]);
            }
            else
            {
                if (sb.Length > 0)
                {
                    sb.Append('\n');
                }

                sb.Append(line);
            }
        }

        return sb.ToString();
    }

    private static string CreateDeterministicUid(string card)
    {
        return "x-webdav-" + Sha256Hex(NormalizeVCard(card))[..32];
    }

    private static string CreateFileName(string uid)
    {
        return Sha256Hex(uid)[..32] + ".vcf";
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