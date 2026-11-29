namespace MediaTaxi.Media;

public static class SdrPreparation
{
    public static string Filter(MediaProbe probe)
    {
        var p = probe.Preparation;
        if (p is null) return "";
        var rgb = p.ColorMatrix == "gbr";
        var input = p.ColorMatrix == "bt601" ? p.Height >= 576 ? "bt601-6-625" : "bt601-6-525" : "bt709";
        var filter = rgb ? "scale=in_range=full:out_range=limited:out_color_matrix=bt709," : "";
        filter += $"colorspace=iall={input}:all=bt709:irange={(rgb || p.InputRange == "limited" ? "tv" : "pc")}:range=tv:format=yuv422p10";
        if (p.Primaries is not ("" or "unknown" or "unspecified")) filter += ":iprimaries=" + p.Primaries;
        if (p.Transfer is not ("" or "unknown" or "unspecified")) filter += ":itrc=" + p.Transfer;
        else if (rgb) filter += ":itrc=iec61966-2-1";
        return filter + ",";
    }
}
