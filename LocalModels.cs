namespace Mistline;

// Only aggregate model and usage counters. Never attribute a whole thread to its creator.
internal static class LocalModels {
    static bool Relevant(ReadOnlySpan<byte> head)=>head.IndexOf("\"session_meta\""u8)>=0||head.IndexOf("\"turn_context\""u8)>=0||head.IndexOf("\"token_count\""u8)>=0;
    readonly record struct Counters(long Input,long Cached,long Write,long Output) {
        public static Counters Read(JsonElement x)=>new(TokenUsage.Count(x,"input_tokens"),
            TokenUsage.Count(x,"cached_input_tokens",true),TokenUsage.Count(x,"cache_write_input_tokens",true),
            TokenUsage.Count(x,"output_tokens"));
        public Counters Delta(Counters prev)=>
            Input<prev.Input||Cached<prev.Cached||Write<prev.Write||Output<prev.Output
                ?this:new(Input-prev.Input,Cached-prev.Cached,Write-prev.Write,Output-prev.Output);
    }

    // Codex installations can relocate a whole month via an NTFS junction.
    // Walk only the fixed year/month/day layout, never an unbounded link tree.
    static IEnumerable<FileInfo> Rollouts(DirectoryInfo root,Action skipped,int depth=0) {
        FileInfo[] files;
        DirectoryInfo[] children;
        try {
            if(root.Attributes.HasFlag(FileAttributes.ReparsePoint)) {
                var target=root.ResolveLinkTarget(true);
                if(target==null || target.FullName.StartsWith(@"\\") ||
                    new DriveInfo(Path.GetPathRoot(target.FullName)!).DriveType!=DriveType.Fixed) {
                    skipped();yield break;
                }
            }
            files=root.GetFiles("rollout-*.jsonl");
            children=depth<3?root.GetDirectories():[];
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {skipped();yield break;}
        foreach(var file in files)
            if(!file.Attributes.HasFlag(FileAttributes.ReparsePoint))yield return file;
        if(depth>=3)yield break;
        foreach(var child in children) {
            if(child.Name.Length!=(depth==0?4:2)||!child.Name.All(char.IsAsciiDigit))continue;
            foreach(var file in Rollouts(child,skipped,depth+1))yield return file;
        }
    }
    public static CenterReport Scan(string home,CancellationToken stop) {
        var paths=new Dictionary<string,FileInfo>(StringComparer.OrdinalIgnoreCase);
        int errors=0;
        foreach(var name in new[]{"sessions","archived_sessions"}) {
            var root=new DirectoryInfo(Path.Combine(home,name));
            if(!root.Exists)continue;
            foreach(var f in Rollouts(root,()=>errors++)) {
                stop.ThrowIfCancellationRequested();
                if(!paths.TryGetValue(f.Name,out var old)||old.Length<f.Length)paths[f.Name]=f;
            }
        }
        var totals=new Dictionary<(DateOnly Day,string Channel,string Model),TokenRow>();
        var warnings=new HashSet<string>();
        var buffer=new byte[65536];
        using var line=new MemoryStream();
        foreach(var file in paths.Values) {
            stop.ThrowIfCancellationRequested();
            string channel="codex",model="未标明模型";
            Counters previous=default;
            void ProcessLine() {
                var bytes=line.GetBuffer().AsMemory(0,(int)line.Length);
                line.SetLength(0);
                var head=bytes.Span[..Math.Min(bytes.Length,256)];
                if(!Relevant(head))return;
                try {
                    using var json=JsonDocument.Parse(bytes);
                    var root=json.RootElement;
                    var data=root.GetProperty("payload");
                    switch(root.GetProperty("type").GetString()) {
                        case "session_meta":
                            channel=data.TryGetProperty("model_provider",out var provider)&&provider.GetString()=="openai"?"codex-official":"codex";
                            break;
                        case "turn_context":
                            model=data.TryGetProperty("model",out var m)&&m.GetString() is { Length:>0 } value?value:"未标明模型";
                            break;
                        case "event_msg" when data.TryGetProperty("type",out var t)&&t.GetString()=="token_count":
                            if(!data.TryGetProperty("info",out var info)||info.ValueKind!=JsonValueKind.Object||
                               !info.TryGetProperty("total_token_usage",out var usage)||usage.ValueKind!=JsonValueKind.Object)return;
                            var current=Counters.Read(usage);
                            var delta=current.Delta(previous);
                            previous=current;
                            if(delta==default)return;
                            var date=DateOnly.FromDateTime(root.GetProperty("timestamp").GetDateTimeOffset().LocalDateTime);
                            var key=(date,channel,model);
                            totals.TryGetValue(key,out var prior);
                            checked {
                                totals[key]=new(date,channel,model,(prior?.Input??0)+Math.Max(0,delta.Input-delta.Cached),
                                    (prior?.Read??0)+delta.Cached,(prior?.Write??0)+delta.Write,
                                    (prior?.Output??0)+delta.Output,(prior?.Requests??0)+1);
                            }
                            break;
                    }
                } catch(Exception e) when(e is JsonException or Notice or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException){errors++;}
            }
            try {
                using var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);
                line.SetLength(0);
                bool skip=false;
                for(int n;(n=input.Read(buffer))>0;) {
                    stop.ThrowIfCancellationRequested();
                    var rest=buffer.AsSpan(0,n);
                    while(!rest.IsEmpty) {
                        int end=rest.IndexOf((byte)'\n');
                        var piece=end<0?rest:rest[..end];
                        // Discard long unrelated lines without constructing a string or retaining chat bodies.
                        if(!skip&&line.Length==0&&piece.Length>=256) {
                            var head=piece[..256];
                            skip=!Relevant(head);
                        }
                        if(!skip&&line.Length+piece.Length>8*1024*1024){skip=true;errors++;}
                        if(!skip)line.Write(piece);
                        if(end<0)break;
                        if(!skip)ProcessLine();
                        line.SetLength(0);skip=false;rest=rest[(end+1)..];
                    }
                }
                if(!skip&&line.Length>0)ProcessLine();
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException){errors++;}
        }
        if(errors>0)warnings.UnionWith(["codex","codex-official"]);
        var rows=totals.Values.ToList();
        _=TokenRow.Merge(rows).Total;
        return new(rows,DateTimeOffset.Now,$"本机 {paths.Count} 份会话文件"+(errors>0?$"，跳过 {errors} 处异常":""),warnings);
    }
}
