using System.Runtime.InteropServices;

/// <summary>Windows Media Foundation 解码的唯一入口。写标准输出的 PCM 由宿主传给独立识别进程。</summary>
internal static partial class Media
{
    [LibraryImport("LearnFast.Media.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int DecodeToPipe(string file);
}
