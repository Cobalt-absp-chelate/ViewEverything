namespace ViewEverything.Native;

internal static class VideoColor
{
    // Use only known FFprobe enum values in the filter graph. Untagged files
    // keep the decoder's normal range and matrix decisions.
    internal static string Filter(string primaries,string transfer,string matrix,string range)
    {
        string? p=primaries?.Trim().ToLowerInvariant() switch{
            "bt709" or "709"=>"bt709",
            "bt470bg" or "pal"=>"bt470bg",
            "smpte170m" or "bt601" or "601"=>"smpte170m",
            "smpte240m"=>"smpte240m",
            "smpte431" or "dci-p3"=>"smpte431",
            "smpte432" or "display-p3" or "p3"=>"smpte432",
            "bt2020" or "2020"=>"bt2020",
            _=>null
        };
        string? t=transfer?.Trim().ToLowerInvariant() switch{
            "bt709" or "709"=>"bt709",
            "smpte170m" or "bt601" or "601"=>"smpte170m",
            "smpte240m"=>"smpte240m",
            "gamma22" or "bt470m"=>"bt470m",
            "gamma28" or "bt470bg"=>"bt470bg",
            "bt2020-10" or "bt2020"=>"bt2020-10",
            "bt2020-12"=>"bt2020-12",
            "smpte2084" or "pq" or "st2084"=>"smpte2084",
            "arib-std-b67" or "hlg"=>"arib-std-b67",
            "iec61966-2-1" or "srgb"=>"iec61966-2-1",
            "iec61966-2-4"=>"iec61966-2-4",
            "smpte428" or "smpte428-1"=>"smpte428",
            "linear"=>"linear",
            _=>null
        };
        string? m=matrix?.Trim().ToLowerInvariant() switch{
            "bt709" or "709"=>"bt709",
            "smpte170m" or "bt601" or "601"=>"smpte170m",
            "bt470bg"=>"bt470bg",
            "smpte240m"=>"smpte240m",
            "fcc"=>"fcc",
            "bt2020nc" or "bt2020ncl" or "bt2020"=>"bt2020nc",
            "bt2020c" or "bt2020cl"=>"bt2020c",
            "rgb" or "gbr"=>"gbr",
            _=>null
        };
        string r=range?.Trim().ToLowerInvariant() switch{
            "pc" or "jpeg" or "full"=>"full",
            "tv" or "mpeg" or "limited"=>"limited",
            _=>"input"
        };
        if(p==null && t==null && m==null)return "";
        bool hdr=t is "smpte2084" or "arib-std-b67";
        p??=m switch{
            "bt470bg" or "smpte170m" or "smpte240m"=>m,
            "bt2020nc" or "bt2020c"=>"bt2020",
            _ when hdr || t is "bt2020-10" or "bt2020-12"=>"bt2020",
            _ when t=="smpte170m"=>"smpte170m",
            _=>"bt709"
        };
        m??=p switch{
            "bt470bg" or "smpte170m" or "smpte240m"=>p,
            "bt2020"=>"bt2020nc",
            _=>"bt709"
        };
        t??=p switch{
            "smpte432"=>"iec61966-2-1",
            "smpte431"=>"smpte428",
            "bt2020"=>"bt2020-10",
            _=>"bt709"
        };
        if(m=="bt2020c" && t is not ("bt2020-10" or "bt2020-12" or "bt709"))m="bt2020nc";
        if(m=="bt709" && t=="bt709" && p=="bt709" && r!="full")return "";

        const string target="p=bt709:t=bt709:m=bt709:r=limited:d=ordered,format=yuv444p";
        string source=$"zscale=pin={p}:min={m}:rin={r}";
        if(hdr){
            // Tone mapping expects linear floating-point RGB. Preserve stream
            // peak metadata so FFmpeg can select the input white point.
            return $"{source}:tin={t}:p=bt709:t=linear:m=gbr:r=full:npl=100,format=gbrpf32le,"+
                "tonemap=tonemap=mobius:param=0.30:desat=2,zscale="+target;
        }
        if(t=="smpte428"){
            // DCI-P3 uses gamma 2.6, which zscale does not expose as an input transfer.
            const string gamma="'maxval*pow(val/maxval,2.6)'";
            return $"{source}:tin=linear:p={p}:t=linear:m=gbr:r=full,format=gbrp16le,"+
                $"lutrgb=r={gamma}:g={gamma}:b={gamma},zscale=pin={p}:tin=linear:min=gbr:rin=full:"+target;
        }
        return $"{source}:tin={t}:"+target;
    }
}
