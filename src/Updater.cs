using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class Updater : IDisposable
{
    private const string Api = "https://api.github.com/repos/aria2/aria2/releases/latest";
    private const string Assets = "https://github.com/aria2/aria2/releases/download/";
    private const int MaxPackage = 50 * 1024 * 1024;
    private readonly string executable;
    private readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = MaxPackage };

    internal Updater(string executable)
    {
        this.executable = executable;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Aria2-Downloader-Windows/1.0");
    }

    internal async Task<Release> Check()
    {
        Version installed = await Task.Run(() => HiddenProcess.ReadAriaVersion(executable));
        string json = await http.GetStringAsync(Api);
        var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        string tag = Get(data, "tag_name");
        Match match = Regex.Match(tag, @"^(?:release-|v)?(\d+\.\d+\.\d+)$");
        if (!match.Success || !Equals(data["draft"], false) || !Equals(data["prerelease"], false))
            throw new IOException("GitHub вернул неожиданный формат стабильного релиза.");
        return new Release {
            Installed = installed, Available = Version.Parse(match.Groups[1].Value), Tag = tag,
            Files = ((IList)data["assets"]).Cast<Dictionary<string, object>>().ToArray()
        };
    }

    internal async Task<string> Install(Release release, IProgress<string> status)
    {
        string namePattern = @"^aria2-" + Regex.Escape(release.Available.ToString()) + @"-win-64bit(?:-build(\d+))?\.zip$";
        var asset = release.Files.Where(file => Regex.IsMatch(Get(file, "name"), namePattern))
            .OrderByDescending(file => BuildNumber(Get(file, "name"), namePattern)).FirstOrDefault();
        if (asset == null) throw new IOException("Для этого релиза нет официального архива Windows x64.");
        string name = Get(asset, "name");
        string digest = await ExpectedDigest(release, asset, name);
        string root = Path.GetDirectoryName(executable);
        string staging = Path.Combine(root, ".aria2-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        string archive = Path.Combine(staging, name);
        string candidate = Path.Combine(staging, "aria2c.exe");
        try
        {
            status.Report("Скачивание официального архива…");
            await Download(AssetUrl(release, asset), archive);
            status.Report("Проверка контрольной суммы и сканирование Microsoft Defender…");
            return await Task.Run(() =>
            {
                if (!String.Equals(digest, ComputeHash(archive, digest.Length), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Контрольная сумма архива не совпала с официальной.");
                using (var package = File.OpenRead(archive))
                using (var zip = new ZipArchive(package, ZipArchiveMode.Read))
                {
                    var entries = zip.Entries.Where(entry => entry.Name.Equals("aria2c.exe", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (entries.Length != 1 || entries[0].Length < 1024 || entries[0].Length > MaxPackage)
                        throw new IOException("В официальном архиве ожидался один исполняемый файл aria2c.exe.");
                    using (var entry = entries[0].Open())
                    using (var file = new FileStream(candidate, FileMode.CreateNew))
                        entry.CopyTo(file);
                }
                ValidateX64(candidate);
                string candidateHash = ComputeHash(candidate, 64);
                ScanWithDefender(staging);
                if (candidateHash != ComputeHash(candidate, 64)) throw new IOException("Файл изменился при сканировании Defender.");
                if (HiddenProcess.ReadAriaVersion(candidate) != release.Available)
                    throw new IOException("Версия исполняемого файла не совпала с версией релиза.");
                status.Report("Установка обновления…");
                return Replace(candidate, release, root, staging);
            });
        }
        finally
        {
            try { Directory.Delete(staging, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private string Replace(string candidate, Release release, string root, string staging)
    {
        Version installed = HiddenProcess.ReadAriaVersion(executable);
        if (installed != release.Installed) throw new IOException("Установленная версия изменилась. Проверьте обновления ещё раз.");
        foreach (var process in Process.GetProcessesByName("aria2c"))
        {
            using (process)
            {
                if (process.HasExited) continue;
                string path;
                try { path = process.MainModule.FileName; }
                catch (InvalidOperationException) { if (process.HasExited) continue; throw; }
                if (string.Equals(path, executable, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Завершите работающий процесс aria2c перед обновлением.");
            }
        }
        string backups = Path.Combine(root, "_backup");
        Directory.CreateDirectory(backups);
        string backup = Path.Combine(backups, "aria2c-" + installed + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
        try
        {
            File.Replace(candidate, executable, backup);
            if (HiddenProcess.ReadAriaVersion(executable) != release.Available)
                throw new IOException("Установленный файл не прошёл проверку версии.");
        }
        catch (Exception failure)
        {
            if (!File.Exists(backup)) throw;
            try
            {
                string restore = Path.Combine(staging, "restore.exe");
                File.Copy(backup, restore);
                if (File.Exists(executable)) File.Replace(restore, executable, null);
                else File.Move(restore, executable);
                if (HiddenProcess.ReadAriaVersion(executable) != installed)
                    throw new IOException("Восстановленный файл не прошёл проверку версии.");
            }
            catch (Exception recovery)
            {
                throw new IOException("Не удалось восстановить aria2 автоматически. Резервная копия: " + backup + "\r\n" + recovery.Message, failure);
            }
            throw new IOException("Обновление отменено, предыдущая версия восстановлена.\r\n" + failure.Message, failure);
        }
        return backup;
    }

    private async Task<string> ExpectedDigest(Release release, Dictionary<string, object> asset, string name)
    {
        Match published = Regex.Match(Get(asset, "digest"), @"^sha256:([0-9a-f]{64})$|^sha512:([0-9a-f]{128})$", RegexOptions.IgnoreCase);
        if (published.Success) return published.Groups[1].Value + published.Groups[2].Value;
        foreach (var file in release.Files)
        {
            string checksumName = Get(file, "name");
            bool individual = Regex.IsMatch(checksumName, "^" + Regex.Escape(name) + @"\.sha(?:256|512)(?:sum)?(?:\.txt)?$", RegexOptions.IgnoreCase);
            if (!individual && !Regex.IsMatch(checksumName, @"^(?:sha(?:256|512)(?:sums?|checksums?)|checksums)(?:\.txt)?$", RegexOptions.IgnoreCase)) continue;
            string checksums = await http.GetStringAsync(AssetUrl(release, file));
            foreach (string line in checksums.Split('\n'))
            {
                Match row = Regex.Match(line.Trim(), @"^([a-fA-F0-9]{128}|[a-fA-F0-9]{64})(?:\s+\*?(?:\./)?(.+))?$");
                if (row.Success && (row.Groups[2].Value == name || (individual && !row.Groups[2].Success)))
                    return row.Groups[1].Value;
                row = Regex.Match(line.Trim(), @"^SHA(?:256|512)\s*\(" + Regex.Escape(name) + @"\)\s*=\s*([a-fA-F0-9]{128}|[a-fA-F0-9]{64})$");
                if (row.Success) return row.Groups[1].Value;
            }
        }
        throw new IOException("Для архива на GitHub не опубликована проверяемая SHA-256 или SHA-512. Установленная версия сохранена.");
    }

    private static string AssetUrl(Release release, Dictionary<string, object> file)
    {
        string expected = Assets + release.Tag + "/" + Uri.EscapeDataString(Get(file, "name"));
        if (Get(file, "browser_download_url") != expected) throw new IOException("Неожиданный адрес файла официального релиза.");
        return expected;
    }

    private async Task Download(string url, string path)
    {
        // Buffering is bounded by HttpClient and the published asset size is checked again below.
        using (var response = await http.GetAsync(url))
        {
            response.EnsureSuccessStatusCode();
            byte[] bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length == 0 || bytes.Length > MaxPackage) throw new IOException("Неожиданный размер архива релиза.");
            await Task.Run(() => File.WriteAllBytes(path, bytes));
        }
    }

    private static string ComputeHash(string path, int hexLength)
    {
        using (var file = File.OpenRead(path))
        using (HashAlgorithm sha = hexLength == 128 ? (HashAlgorithm)SHA512.Create() : SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    private static void ValidateX64(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var file = new BinaryReader(stream))
        {
            if (file.ReadUInt16() != 0x5A4D) throw new IOException("Полученный файл не является Windows PE.");
            stream.Position = 0x3C;
            stream.Position = file.ReadUInt32();
            if (file.ReadUInt32() != 0x4550 || file.ReadUInt16() != 0x8664)
                throw new IOException("Полученный файл не является Windows x64.");
        }
    }

    private static void ScanWithDefender(string folder)
    {
        string platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\Platform");
        string scanner = null;
        if (Directory.Exists(platform))
            scanner = Directory.GetDirectories(platform).Select(path => new { Path = path, Version = PlatformVersion(path) })
                .OrderByDescending(path => path.Version).Select(path => Path.Combine(path.Path, "MpCmdRun.exe")).FirstOrDefault(File.Exists);
        if (scanner == null) scanner = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
        try { HiddenProcess.Run(scanner, 120000, "-Scan", "-ScanType", "3", "-File", folder, "-DisableRemediation"); }
        catch (IOException error) { throw DefenderFailure(error); }
        catch (Win32Exception error) { throw DefenderFailure(error); }
    }

    private static IOException DefenderFailure(Exception error)
    {
        return new IOException("Microsoft Defender не подтвердил безопасность обновления.\r\n" + error.Message, error);
    }

    private static Version PlatformVersion(string path)
    {
        Version version;
        return Version.TryParse(Path.GetFileName(path).Split('-')[0], out version) ? version : new Version();
    }

    private static int BuildNumber(string name, string pattern)
    {
        int value;
        return int.TryParse(Regex.Match(name, pattern).Groups[1].Value, out value) ? value : 0;
    }

    private static string Get(Dictionary<string, object> values, string key)
    {
        object value;
        return values.TryGetValue(key, out value) ? Convert.ToString(value) : "";
    }

    public void Dispose() { http.Dispose(); }
}

internal sealed class Release
{
    internal Version Installed, Available;
    internal string Tag;
    internal Dictionary<string, object>[] Files;
}
