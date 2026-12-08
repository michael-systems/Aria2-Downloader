using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures", false);
        AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.2", false);
        AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.3", false);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string key;
        using (var sha = SHA256.Create())
            key = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        bool first;
        using (var mutex = new Mutex(true, @"Local\Aria2Downloader-" + key.Replace('/', '_'), out first))
        {
            if (!first)
            {
                MessageBox.Show("Aria2 Downloader уже запущен из этой папки.", "Aria2 Downloader");
                return;
            }
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                using (var form = new MainForm(root)) Application.Run(form);
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Aria2 Downloader", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

internal static class HiddenProcess
{
    internal static ProcessStartInfo Info(string file, params string[] arguments)
    {
        var quoted = Array.ConvertAll(arguments, Quote);
        return new ProcessStartInfo(file, string.Join(" ", quoted))
        {
            WorkingDirectory = Path.GetDirectoryName(file), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
    }

    private static string Quote(string value)
    {
        return "\"" + Regex.Replace(value, "(\\\\*)\"|(\\\\+)$", match =>
            match.Groups[1].Success ? match.Groups[1].Value + match.Groups[1].Value + "\\\"" : match.Value + match.Value) + "\"";
    }

    internal static string Run(string file, int timeout, params string[] arguments)
    {
        if (!File.Exists(file)) throw new FileNotFoundException("Файл не найден: " + file);
        using (var process = Process.Start(Info(file, arguments)))
        {
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeout))
            {
                process.Kill();
                throw new IOException("Время ожидания истекло: " + Path.GetFileName(file));
            }
            string output = (stdout.GetAwaiter().GetResult() + Environment.NewLine + stderr.GetAwaiter().GetResult()).Trim();
            if (process.ExitCode != 0)
                throw new IOException(Path.GetFileName(file) + " завершился с кодом " + process.ExitCode + ".\r\n" + output);
            return output;
        }
    }

    internal static Version ReadAriaVersion(string executable)
    {
        Match match = Regex.Match(Run(executable, 10000, "--version"), @"(?m)^aria2 version (\d+\.\d+\.\d+)\b");
        if (!match.Success) throw new IOException("Не удалось определить версию aria2.");
        return Version.Parse(match.Groups[1].Value);
    }
}
