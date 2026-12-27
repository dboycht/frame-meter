using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

internal sealed class EmbeddedRuntime : IDisposable
{
    readonly string directory;
    FileStream configuration;
    FileStream executable;
    bool licenseExtracted;

    internal EmbeddedRuntime() : this(Path.GetTempPath()) { }

    internal EmbeddedRuntime(string temporaryRoot)
    {
        directory = Path.Combine(temporaryRoot, "FrameMeterLite-" + Guid.NewGuid().ToString("N"));
    }

    internal string ConfigurationPath()
    {
        if (configuration == null) configuration = ExtractLocked("FrameMeterLite.exe.config");
        return configuration.Name;
    }

    internal string PresentMonPath()
    {
        if (executable == null) {
            if (!licenseExtracted) {
                Extract("PresentMon-LICENSE.txt");
                licenseExtracted = true;
            }
            executable = ExtractLocked("PresentMon.exe");
        }
        return executable.Name;
    }

    string Extract(string name)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        using (Stream resource = OpenResource(name))
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
            try { resource.CopyTo(file); }
            catch {
                file.Dispose();
                TryDelete(path);
                throw;
            }
        }
        return path;
    }

    FileStream ExtractLocked(string name)
    {
        string path = Extract(name);
        try {
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try {
                using (Stream resource = OpenResource(name))
                using (var sha256 = SHA256.Create()) {
                    if (!sha256.ComputeHash(resource).SequenceEqual(sha256.ComputeHash(file)))
                        throw new IOException("Embedded runtime verification failed: " + name);
                }
                return file;
            } catch {
                file.Dispose();
                throw;
            }
        } catch {
            TryDelete(path);
            throw;
        }
    }

    static Stream OpenResource(string name)
    {
        return typeof(EmbeddedRuntime).Assembly.GetManifestResourceStream("FrameMeter.Runtime." + name)
            ?? throw new IOException("Missing embedded runtime file: " + name);
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        executable?.Dispose();
        configuration?.Dispose();
        TryDelete(Path.Combine(directory, "PresentMon.exe"));
        TryDelete(Path.Combine(directory, "PresentMon-LICENSE.txt"));
        TryDelete(Path.Combine(directory, "FrameMeterLite.exe.config"));
        try { Directory.Delete(directory); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
