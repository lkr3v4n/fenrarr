namespace Fenrarr.Core;

public static class SafeText
{
    /// <summary>File and entry names are hostile input: keep them short and on one line in logs.</summary>
    public static string Printable(string? text)
    {
        const int limit = 200;
        var clean = string.Concat((text ?? "").Take(limit).Select(c => char.IsControl(c) ? '?' : c));
        return text?.Length > limit ? clean + "..." : clean;
    }
}
