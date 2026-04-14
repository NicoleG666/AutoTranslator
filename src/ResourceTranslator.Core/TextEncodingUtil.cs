using System;
using System.IO;
using System.Text;

namespace ResourceTranslator.Core;

public static class TextEncodingUtil
{
    public static (string Text, Encoding Encoding) ReadAllTextWithAutoEncoding(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> bom = stackalloc byte[4];
        int read = fs.Read(bom);
        fs.Position = 0;

        Encoding encoding =
            read >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) :
            read >= 2 && bom[0] == 0xFF && bom[1] == 0xFE ? Encoding.Unicode :
            read >= 2 && bom[0] == 0xFE && bom[1] == 0xFF ? Encoding.BigEndianUnicode :
            Encoding.Default;

        using var sr = new StreamReader(fs, encoding, detectEncodingFromByteOrderMarks: false);
        string text = sr.ReadToEnd();
        return (text, encoding);
    }

    public static void WriteAllTextKeepingEncoding(string path, string text, Encoding encoding)
    {
        // Preserve the same encoding RH accepted for the input script as much as possible.
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var sw = new StreamWriter(fs, encoding);
        sw.Write(text);
    }
}

