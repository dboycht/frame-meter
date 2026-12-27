using System;
using System.IO;
using System.Xml;
using System.Xml.Serialization;

internal sealed class SettingsStore
{
    static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Options));
    readonly string path;

    internal SettingsStore(string path) { this.path = path; }

    internal Options Load(out string warning)
    {
        warning = null;
        try { return ReadExisting() ?? InitialOptions(); }
        catch (Exception error) when (error is InvalidDataException || error is IOException || error is UnauthorizedAccessException) {
            warning = error.Message;
            return InitialOptions();
        }
    }

    static Options InitialOptions()
    {
        return new Options {
            CaptureMode = CaptureMode.Pointer, DisplayText = DisplayTemplate.DefaultText,
            Gpu = true, LowFps = true, DedicatedGpuMemory = true
        };
    }

    Options ReadExisting()
    {
        try {
            using (var input = File.OpenRead(path))
            using (var xml = XmlReader.Create(input, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2 * 1024 * 1024
            })) {
                if (Serializer.Deserialize(xml) is Options options) {
                    while (xml.Read()) { }
                    return options;
                }
                throw Unreadable();
            }
        } catch (FileNotFoundException) { return null; }
          catch (DirectoryNotFoundException) { return null; }
          catch (Exception error) when (error is InvalidOperationException || error is XmlException) {
            throw Unreadable(error);
        }
    }

    InvalidDataException Unreadable(Exception cause = null)
    {
        return new InvalidDataException(UiLanguage.Text("现有设置文件无法读取。请先备份或移走该文件，再保存当前设置。") + "\n" + path, cause);
    }

    internal void Save(Options options)
    {
        ReadExisting();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        WriteAtomically(path, output => Serializer.Serialize(output, options));
    }

    internal static void WriteAtomically(string path, Action<Stream> write)
    {
        string pending = Path.Combine(Path.GetDirectoryName(path), ".frame-meter-" + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                write(output);
                output.Flush(true);
            }
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        } finally {
            try { File.Delete(pending); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
