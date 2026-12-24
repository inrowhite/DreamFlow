using System.Security.Cryptography;
using System.Text;

namespace DreamFlow.Core;

internal enum BodyState { Available, Missing, Expired, Corrupt, Unavailable }

internal readonly record struct CallBody(BodyState State,string Text="")
{
    internal string Notice => State switch
    {
        BodyState.Missing => "正文副本已清理或未随备份保存，费用记录仍保留。",
        BodyState.Expired => "正文副本已过期，费用记录仍保留。",
        BodyState.Corrupt => "正文副本校验失败，费用记录仍保留。",
        BodyState.Unavailable => "正文副本暂时无法读取，请稍后重试读取，无需重新生成。",
        _ => ""
    };
}

// 可丢弃的正文和必须保留的计量证据分开。文件名只从本地任务主键生成。
internal static class CallJournal
{
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    internal const int MaxChars=16*1024*1024;
    internal static string FileName(Profile profile,Guid task) => Path.Combine(profile.Root,"Temp",$"model-{task:N}.parts");
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static void Append(Profile profile,Guid task,string reply,int previous)
    {
        if (reply.Length==previous) return;
        using var file=new FileStream(FileName(profile,task),previous==0?FileMode.CreateNew:FileMode.Append,FileAccess.Write,FileShare.None);
        using var writer=new BinaryWriter(file);
        if (previous==0) writer.Write(task.ToByteArray());
        var bytes=Encoding.UTF8.GetBytes(reply[previous..]);
        writer.Write(bytes.Length);
        writer.Write(bytes);
        file.Flush(true);
    }

    // 旧版试聊和中断草稿允许断尾。成功收件需要完整的文件和匹配的正文。
    internal static CallBody Read(string path,Guid id,CallReceipt? receipt=null)
    {
        // 只有追加失败的草稿可指定最后一次确认的帧边界。成功收件始终校验整个文件。
        int? saved=receipt?.SavedChars;
        if (saved.HasValue && (receipt!.Outcome!="失败" || saved is <0 or >MaxChars))
            return new(BodyState.Corrupt);
        try
        {
            using var file=File.OpenRead(path);
            if (File.GetLastWriteTimeUtc(file.SafeFileHandle)<DateTime.UtcNow.AddHours(-24))
                return new(BodyState.Expired);
            using var reader=new BinaryReader(file);
            if (!reader.ReadBytes(16).SequenceEqual(id.ToByteArray())) return new(BodyState.Corrupt);
            var reply=new StringBuilder();
            while (file.Position<file.Length && reply.Length!=saved)
            {
                int length=file.Length-file.Position>=4?reader.ReadInt32():0;
                if (length>0 && length<=file.Length-file.Position && length<=3*(MaxChars-reply.Length))
                {
                    var part=Utf8.GetString(reader.ReadBytes(length));
                    if (part.Length<=MaxChars-reply.Length)
                    {
                        reply.Append(part);
                        continue;
                    }
                }
                if (receipt?.Outcome=="成功") return new(BodyState.Corrupt);
                break;
            }
            string text=reply.ToString();
            if (saved.HasValue && text.Length!=saved || receipt!=null &&
                (Hash(text)!=receipt.BodyHash || receipt.Outcome=="成功" && text.Length==0))
                return new(BodyState.Corrupt);
            return new(BodyState.Available,text);
        }
        catch (DecoderFallbackException) { return new(BodyState.Corrupt); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { return new(BodyState.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return new(BodyState.Unavailable); }
    }

    internal static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void Clean(Profile profile)
    {
        foreach (var path in Directory.EnumerateFiles(Path.Combine(profile.Root,"Temp"),"model-*.parts"))
        {
            var name=Path.GetFileNameWithoutExtension(path);
            if (name.Length!=38 || !Guid.TryParseExact(name[6..],"N",out _)) continue;
            try
            {
                if (File.GetLastWriteTimeUtc(path)<DateTime.UtcNow.AddHours(-24)) Remove(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
