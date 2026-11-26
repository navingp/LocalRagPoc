using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: dotnet run -- <wordpress-export.xml> [output-folder]");
    return;
}

var xmlPath = Path.GetFullPath(args[0]);
var outputFolder = Path.GetFullPath(args.Length == 2 ? args[1] : "blog-text-files");

if (!File.Exists(xmlPath))
{
    Console.Error.WriteLine($"Export file was not found: {xmlPath}");
    return;
}

Directory.CreateDirectory(outputFolder);

var content = XNamespace.Get("http://purl.org/rss/1.0/modules/content/");
var wp = XNamespace.Get("http://wordpress.org/export/1.2/");
var created = 0;

var settings = new XmlReaderSettings
{
    DtdProcessing = DtdProcessing.Prohibit,
    IgnoreComments = true,
    IgnoreWhitespace = true
};

using var reader = XmlReader.Create(xmlPath, settings);
while (reader.ReadToFollowing("item"))
{
    // Read one RSS item at a time instead of loading the 82 MB export into memory.
    var item = (XElement)XNode.ReadFrom(reader);
    var postType = (string?)item.Element(wp + "post_type");
    var status = (string?)item.Element(wp + "status");

    // WordPress exports posts, pages, attachments, and other entities. Keep published blog posts.
    if (!string.Equals(postType, "post", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(status, "publish", StringComparison.OrdinalIgnoreCase))
    {
        continue;
    }

    var title = ((string?)item.Element("title") ?? "Untitled post").Trim();
    var postId = ((string?)item.Element(wp + "post_id") ?? "unknown").Trim();
    var html = (string?)item.Element(content + "encoded") ?? string.Empty;
    var body = ToPlainText(html);
    var fileName = $"{created + 1:D4}-{postId}-{ToSafeFileName(title)}.txt";
    var filePath = GetAvailablePath(Path.Combine(outputFolder, fileName));

    var text = string.IsNullOrWhiteSpace(body)
        ? title + Environment.NewLine
        : title + Environment.NewLine + Environment.NewLine + body + Environment.NewLine;

    File.WriteAllText(filePath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    created++;
}

Console.WriteLine($"Created {created} text file(s) in: {outputFolder}");

static string ToPlainText(string html)
{
    // Preserve meaningful block boundaries before decoding/removing markup.
    var text = Regex.Replace(html, @"<!--\s*/?wp:[\s\S]*?-->", "", RegexOptions.IgnoreCase);
    text = Regex.Replace(text, @"<(br\s*/?|/p|/div|/h[1-6]|/li|/blockquote|/figure)\s*>", "\n", RegexOptions.IgnoreCase);
    text = Regex.Replace(text, @"<[^>]+>", "");
    text = WebUtility.HtmlDecode(text).Replace('\u00A0', ' ');
    text = Regex.Replace(text, @"[ \t]+\r?\n", "\n");
    text = Regex.Replace(text, @"\r?\n[ \t]*\r?\n[ \t]*(?:\r?\n[ \t]*)+", "\n\n");
    return text.Trim();
}

static string ToSafeFileName(string value)
{
    var invalid = Path.GetInvalidFileNameChars();
    var safe = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    safe = Regex.Replace(safe, @"\s+", " ").Trim().Trim('.');
    if (string.IsNullOrWhiteSpace(safe)) safe = "Untitled post";
    return safe.Length <= 100 ? safe : safe[..100].TrimEnd();
}

static string GetAvailablePath(string proposedPath)
{
    if (!File.Exists(proposedPath)) return proposedPath;

    var directory = Path.GetDirectoryName(proposedPath)!;
    var name = Path.GetFileNameWithoutExtension(proposedPath);
    var extension = Path.GetExtension(proposedPath);
    for (var suffix = 2; ; suffix++)
    {
        var candidate = Path.Combine(directory, $"{name}-{suffix}{extension}");
        if (!File.Exists(candidate)) return candidate;
    }
}
