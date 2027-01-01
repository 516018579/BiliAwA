using System.Globalization;
using System.Text;

namespace BiliAwA.Core;

/// <summary>Writes the merged danmaku list as a Bilibili-compatible XML document.</summary>
public static class DanmakuExport
{
    public static string SuggestedFileName(string bvid, string title, string partName, int pageNo, int pageCount)
    {
        var stem = title.Trim();
        if (stem.Length == 0) stem = bvid.Trim();
        if (stem.Length == 0) stem = "弹幕";
        if (pageCount > 1 && pageNo > 0)
        {
            stem += " - P" + pageNo.ToString(CultureInfo.InvariantCulture);
            var part = partName.Trim();
            if (part.Length > 0) stem += " " + part;
        }
        stem = Sanitize(stem);
        if (stem.Length == 0) stem = bvid.Trim();
        if (stem.Length == 0) stem = "弹幕";
        if (stem.Length > 80) stem = stem[..80].TrimEnd(' ', '.');
        return stem + ".xml";
    }

    public static string ToXml(long cid, IReadOnlyList<Danmaku> comments)
    {
        ArgumentNullException.ThrowIfNull(comments);
        var sb = new StringBuilder(Math.Max(256, comments.Count * 96));
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<i>\n");
        sb.Append("  <chatserver>chat.bilibili.com</chatserver>\n");
        sb.Append("  <chatid>").Append(cid.ToString(CultureInfo.InvariantCulture)).Append("</chatid>\n");
        sb.Append("  <mission>0</mission>\n");
        sb.Append("  <maxlimit>").Append(comments.Count.ToString(CultureInfo.InvariantCulture)).Append("</maxlimit>\n");
        sb.Append("  <state>0</state>\n");
        sb.Append("  <real_name>0</real_name>\n");
        sb.Append("  <source>k-v</source>\n");
        foreach (var dm in comments)
        {
            var time = double.IsFinite(dm.Time) ? Math.Max(0, dm.Time) : 0;
            var mode = dm.Mode > 0 ? dm.Mode : 1;
            var size = dm.Size > 0 ? Math.Clamp(dm.Size, 12, 64) : 25;
            var color = dm.Color & 0xFFFFFF;
            var uid = Math.Max(0, dm.Uid);
            sb.Append("  <d p=\"")
                .Append(time.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                .Append(mode.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(size.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(color.ToString(CultureInfo.InvariantCulture)).Append(",0,0,")
                .Append(uid.ToString(CultureInfo.InvariantCulture)).Append(",0\">");
            AppendXmlText(sb, dm.Text);
            sb.Append("</d>\n");
        }
        sb.Append("</i>\n");
        return sb.ToString();
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        var pendingSpace = false;
        foreach (var ch in name)
        {
            if (ch < 0x20 || "<>:\"/\\|?*".IndexOf(ch) >= 0)
            {
                pendingSpace = true;
                continue;
            }
            if (ch == ' ' || ch == '\t')
            {
                pendingSpace = true;
                continue;
            }
            if (pendingSpace && sb.Length > 0) sb.Append(' ');
            pendingSpace = false;
            sb.Append(ch);
        }
        return sb.ToString().Trim(' ', '.');
    }

    private static void AppendXmlText(StringBuilder sb, string text)
    {
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                case '\r':
                case '\n':
                case '\t': sb.Append(' '); break;
                default:
                    if (ch >= 0x20 && ch != '\uFFFE' && ch != '\uFFFF') sb.Append(ch);
                    break;
            }
        }
    }
}
