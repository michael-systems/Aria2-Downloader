using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class MainForm : Form
{
    private readonly TextBox urls = new TextBox { Name = "Urls", Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MaxLength = 0 };
    private readonly TextBox folder = new TextBox { Name = "Folder" };
    private readonly Button browse = new Button { Name = "Browse", Text = "Выбрать…" };
    private readonly Button download = new Button { Name = "Download", Text = "Скачать", Width = 105 };
    private readonly Button pause = new Button { Name = "Pause", Text = "Остановить", Width = 114 };
    private readonly Button resume = new Button { Name = "Resume", Text = "Продолжить", Width = 114 };
    private readonly Button update = new Button { Name = "Update", Text = "Проверить обновления" };
    private readonly Label version = new Label { Name = "Version", Text = "aria2", TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label summary = new Label { Name = "Summary", Text = "Очередь пуста", TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly Label message = new Label { Name = "Message", Text = "Готово", TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly DataGridView grid = new DataGridView { Name = "Transfers", ReadOnly = true, RowHeadersVisible = false, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, AllowUserToResizeRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = SystemColors.Window };
    private readonly Timer timer = new Timer { Interval = 600 };
    private readonly ToolTip hints = new ToolTip();
    private readonly Dictionary<string, DataGridViewRow> rows = new Dictionary<string, DataGridViewRow>();
    private readonly string executable, stateDirectory, preferences;
    private readonly AriaEngine engine;
    private readonly Updater updater;
    private Task polling = Task.CompletedTask;
    private List<Transfer> transfers = new List<Transfer>();
    private bool busy, closing, mayClose, closeRequested, connected;

    internal MainForm(string root)
    {
        executable = Path.Combine(root, "aria2c.exe");
        stateDirectory = Path.Combine(root, ".aria2-downloader");
        preferences = Path.Combine(stateDirectory, "folder.txt");
        engine = new AriaEngine(executable, stateDirectory);
        updater = new Updater(executable);

        SuspendLayout();
        Text = "Aria2 Downloader";
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 490);
        MinimumSize = new Size(670, 410);

        BuildLayout();
        folder.Text = LoadFolder(root);
        RefreshButtons();
        Shown += async (sender, args) => await Act(async () => {
            await RefreshVersion();
            if (File.Exists(Path.Combine(stateDirectory, "queue.txt"))) await engine.Start();
            await Poll();
        });
        browse.Click += (sender, args) => ChooseFolder();
        download.Click += async (sender, args) => await Act(AddLinks);
        pause.Click += async (sender, args) => await Act(async () => { await engine.Pause(); Status("Загрузки остановлены. Их можно продолжить."); await Poll(); });
        resume.Click += async (sender, args) => await Act(async () => { await engine.Resume(); Status("Загрузки продолжены."); await Poll(); });
        update.Click += async (sender, args) => await Act(CheckUpdates);
        timer.Tick += (sender, args) => { if (!busy && polling.IsCompleted && (connected || engine.Running)) polling = Poll(); };
        FormClosing += CloseWindow;
        timer.Start();
        ResumeLayout(true);
    }

    private void BuildLayout()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 8, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        foreach (int height in new[] { 35, 24, 106, 24, 35, 40, 0, 28 })
            layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        Controls.Add(layout);

        Add(layout, version, 0, 0);
        Add(layout, update, 1, 0);
        Add(layout, new Label { Text = "Ссылки (по одной на строку)", TextAlign = ContentAlignment.BottomLeft }, 0, 1, 2);
        urls.AccessibleName = "Ссылки";
        Add(layout, urls, 0, 2, 2);
        Add(layout, new Label { Text = "Папка сохранения", TextAlign = ContentAlignment.BottomLeft }, 0, 3, 2);
        folder.AccessibleName = "Папка сохранения";
        Add(layout, folder, 0, 4);
        browse.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        browse.Size = new Size(115, 28);
        layout.Controls.Add(browse, 1, 4);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        foreach (Button button in new[] { download, pause, resume }) { button.Height = 30; buttons.Controls.Add(button); }
        summary.Width = 305;
        summary.Height = 32;
        buttons.Controls.Add(summary);
        Add(layout, buttons, 0, 5, 2);

        grid.AccessibleName = "Загрузки";
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.RowTemplate.Height = 25;
        AddColumn("Файл", 36, 115);
        AddColumn("Прогресс", 27, 110);
        AddColumn("Скорость", 15, 85);
        AddColumn("Состояние", 22, 110);
        grid.CellPainting += DrawProgress;
        Add(layout, grid, 0, 6, 2);
        Add(layout, message, 0, 7, 2);
        ActiveControl = urls;
    }

    private static void Add(TableLayoutPanel layout, Control control, int column, int row, int span = 1)
    {
        control.Dock = DockStyle.Fill;
        layout.Controls.Add(control, column, row);
        if (span > 1) layout.SetColumnSpan(control, span);
    }

    private void AddColumn(string name, float weight, int minimum)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight, MinimumWidth = minimum, SortMode = DataGridViewColumnSortMode.NotSortable });
    }

    private void DrawProgress(object sender, DataGridViewCellPaintingEventArgs args)
    {
        if (args.RowIndex < 0 || args.ColumnIndex != 1) return;
        var item = (Transfer)grid.Rows[args.RowIndex].Tag;
        if (item == null || item.Total <= 0) return;
        args.Paint(args.CellBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
        var bar = args.CellBounds;
        bar.Inflate(-3, -4);
        bar.Width = Math.Max(0, (int)(bar.Width * Math.Min(1.0, (double)item.Done / item.Total)));
        bool selected = (args.State & DataGridViewElementStates.Selected) != 0;
        using (var color = new SolidBrush(selected ? Color.FromArgb(64, Color.White) : Color.FromArgb(210, 235, 250)))
            args.Graphics.FillRectangle(color, bar);
        var textBounds = args.CellBounds;
        textBounds.Inflate(-5, 0);
        TextRenderer.DrawText(args.Graphics, Convert.ToString(args.FormattedValue), args.CellStyle.Font, textBounds,
            selected ? args.CellStyle.SelectionForeColor : args.CellStyle.ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        args.Handled = true;
    }

    private string LoadFolder(string root)
    {
        foreach (string file in new[] { preferences, Path.Combine(root, "last-folder.txt") })
        {
            try
            {
                if (File.Exists(file))
                {
                    string saved = File.ReadAllText(file).Trim();
                    if (AbsoluteFolder(saved)) return saved;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private void RememberFolder(string path)
    {
        Directory.CreateDirectory(stateDirectory);
        string temporary = preferences + ".new";
        File.WriteAllText(temporary, path);
        if (File.Exists(preferences)) File.Replace(temporary, preferences, null);
        else File.Move(temporary, preferences);
    }

    private void ChooseFolder()
    {
        try
        {
            string path = FolderPicker.Show(Handle, folder.Text);
            if (path == null) return;
            folder.Text = path;
            RememberFolder(path);
            Status("Папка сохранения выбрана.");
        }
        catch (Exception error) { ShowError("Не удалось выбрать или запомнить папку.", error); }
    }

    private async Task AddLinks()
    {
        var links = new List<string>();
        string[] lines = urls.Lines;
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line.Length == 0) continue;
            Uri uri;
            if (line.Any(char.IsControl) || !Uri.TryCreate(line, UriKind.Absolute, out uri) || string.IsNullOrEmpty(uri.Host) ||
                !(uri.Scheme == "http" || uri.Scheme == "https" || uri.Scheme == "ftp"))
                throw new IOException("Строка " + (index + 1) + ": нужна ссылка HTTP, HTTPS или FTP.");
            // Preserve the original path and query, including escapes used in signed links.
            string address = Regex.Replace(line, @"^([a-zA-Z]+://(?:[^/?#]*@)?)(\[[^\]]+\]|[^:/?#]+)",
                match => match.Groups[2].Value.Any(character => character > 127)
                    ? match.Groups[1].Value + uri.IdnHost : match.Value);
            links.Add(Regex.Replace(address, @"[^\x21-\x7e]+", match => Uri.EscapeDataString(match.Value)));
        }
        if (links.Count == 0) throw new IOException("Вставьте хотя бы одну ссылку.");
        string path = folder.Text.Trim();
        if (!AbsoluteFolder(path)) throw new IOException("Введите полный путь к папке сохранения.");
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(path);
        RememberFolder(path);
        folder.Text = path;
        await engine.Start();
        int added = 0;
        try
        {
            foreach (string link in links) { await engine.Add(link, path); added++; }
        }
        finally
        {
            urls.Lines = links.Skip(added).ToArray();
        }
        await Poll();
        await engine.Save();
        Status("Добавлено в очередь: " + added);
    }

    private static bool AbsoluteFolder(string path)
    {
        return Regex.IsMatch(path, @"^(?:[a-zA-Z]:[\\/]|\\\\[^\\]+\\[^\\]+)");
    }

    private async Task Poll()
    {
        try
        {
            if (!engine.Running)
            {
                if (connected) Status("Процесс aria2 завершился. Запустите загрузку снова или перезапустите программу.");
                connected = false;
                return;
            }
            transfers = await engine.Snapshot();
            connected = true;
            RenderTransfers();
        }
        catch (Exception error)
        {
            connected = false;
            Status("Связь с aria2 прервана. " + error.Message);
        }
        finally { RefreshButtons(); }
    }

    private void RenderTransfers()
    {
        var gone = new HashSet<string>(rows.Keys);
        foreach (Transfer item in transfers)
        {
            DataGridViewRow row;
            if (!rows.TryGetValue(item.Id, out row))
            {
                row = grid.Rows[grid.Rows.Add()];
                rows.Add(item.Id, row);
            }
            gone.Remove(item.Id);
            row.Tag = item;
            row.Cells[0].Value = item.Name;
            row.Cells[0].ToolTipText = item.Name;
            row.Cells[1].Value = item.Total > 0 ? String.Format("{0:0}% · {1} / {2}", Math.Min(100, item.Done * 100.0 / item.Total), SizeText(item.Done), SizeText(item.Total))
                : item.State == "complete" ? "100%" : item.Done > 0 ? SizeText(item.Done) : "—";
            row.Cells[2].Value = item.State == "active" ? SizeText(item.Speed) + "/с" : "—";
            row.Cells[3].Value = StateText(item);
            row.Cells[3].ToolTipText = item.Error;
            row.Cells[3].Style.ForeColor = item.State == "error" ? Color.Firebrick : grid.ForeColor;
        }
        foreach (string id in gone) { grid.Rows.Remove(rows[id]); rows.Remove(id); }
        int active = transfers.Count(item => item.State == "active");
        int waiting = transfers.Count(item => item.State == "waiting" || item.State == "paused");
        long speed = transfers.Where(item => item.State == "active").Sum(item => item.Speed);
        summary.Text = transfers.Count == 0 ? "Очередь пуста" : String.Format("Активно: {0}   В очереди: {1}   {2}/с", active, waiting, SizeText(speed));
    }

    private static string StateText(Transfer item)
    {
        switch (item.State)
        {
            case "active": return "Скачивается";
            case "waiting": return "Ожидает";
            case "paused": return "Остановлено";
            case "complete": return "Готово";
            case "removed": return "Удалено";
            case "error":
                switch (item.Code)
                {
                    case "2": return "Время ожидания истекло";
                    case "3": return "Файл недоступен";
                    case "6": return "Ошибка сети";
                    case "9": return "Мало места на диске";
                    case "19": return "Не найден сервер (DNS)";
                    case "22": return "Ошибка ответа сервера";
                    default: return "Ошибка aria2 (" + item.Code + ")";
                }
            default: return item.State;
        }
    }

    private static string SizeText(long value)
    {
        string[] units = { "Б", "КиБ", "МиБ", "ГиБ", "ТиБ" };
        double size = value;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return size.ToString(unit == 0 ? "0" : "0.#", CultureInfo.CurrentCulture) + " " + units[unit];
    }

    private bool HasRunningTransfers()
    {
        return transfers.Any(item => item.State == "active" || item.State == "waiting");
    }

    private void RefreshButtons()
    {
        bool ready = !busy && !closing;
        browse.Enabled = download.Enabled = ready;
        pause.Enabled = ready && connected && HasRunningTransfers();
        resume.Enabled = ready && connected && transfers.Any(item => item.State == "paused");
        update.Enabled = ready && File.Exists(executable) && (!engine.Running || (connected && !HasRunningTransfers()));
    }

    private async Task RefreshVersion()
    {
        try { version.Text = "aria2 " + await Task.Run(() => HiddenProcess.ReadAriaVersion(executable)); }
        catch (Exception error) { version.Text = "aria2 недоступна"; Status(error.Message); }
    }

    private async Task CheckUpdates()
    {
        if (engine.Running && (await engine.Snapshot()).Any(item => item.State == "active" || item.State == "waiting"))
            throw new IOException("Остановите или завершите загрузки перед обновлением.");
        Status("Проверка обновлений GitHub…");
        Release release;
        try { release = await updater.Check(); }
        catch (HttpRequestException error) { throw new IOException("GitHub недоступен. Проверьте подключение к Интернету.\r\n" + error.GetBaseException().Message); }
        catch (TaskCanceledException) { throw new IOException("GitHub не ответил вовремя. Проверьте подключение к Интернету."); }
        string versions = "Установленная версия: " + release.Installed + "\r\nПоследняя стабильная версия: " + release.Available;
        if (release.Available <= release.Installed)
        {
            Status("Обновлений нет.");
            MessageBox.Show(this, versions + "\r\n\r\nОбновлений нет.", "Проверка обновлений", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (MessageBox.Show(this, versions + "\r\n\r\nУстановить обновление?", "Обновление aria2", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            Status("Установка обновления отменена.");
            return;
        }

        bool restart = engine.Running;
        if (restart) await engine.Stop();
        string backup = null;
        Exception failure = null;
        try { backup = await updater.Install(release, new Progress<string>(Status)); }
        catch (Exception error) { failure = error; }
        await RefreshVersion();
        if (restart)
        {
            try { await engine.Start(); await Poll(); }
            catch (Exception error) { connected = false; Status(error.Message); }
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        Status("Установлена aria2 " + release.Available + ".");
        MessageBox.Show(this, "Установлена aria2 " + release.Available + ".\r\n\r\nРезервная копия:\r\n" + backup, "Обновление aria2");
    }

    private async Task Act(Func<Task> operation)
    {
        if (busy || closing) return;
        busy = true;
        RefreshButtons();
        try { await polling; await operation(); }
        catch (Exception error) { ShowError("Операция не выполнена.", error); }
        finally
        {
            busy = false;
            RefreshButtons();
            if (closeRequested) BeginInvoke(new Action(Close));
        }
    }

    private async void CloseWindow(object sender, FormClosingEventArgs args)
    {
        if (mayClose) return;
        args.Cancel = true;
        if (closing) return;
        if (busy) { closeRequested = true; return; }
        closing = true;
        timer.Stop();
        RefreshButtons();
        Status("Сохранение очереди и завершение aria2…");
        try { await polling; await engine.Stop(); }
        catch (Exception error) { ShowError("Очередь могла сохраниться не полностью.", error); }
        // Post closing even when no child was started, so the canceled event can unwind first.
        BeginInvoke(new Action(() => { mayClose = true; Close(); }));
    }

    private void Status(string text) { message.Text = text.Replace('\r', ' ').Replace('\n', ' '); hints.SetToolTip(message, text); }

    private void ShowError(string title, Exception error)
    {
        Status(title + " " + error.Message);
        MessageBox.Show(this, error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); hints.Dispose(); engine.Dispose(); updater.Dispose(); }
        base.Dispose(disposing);
    }
}

internal static class FolderPicker
{
    private const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800;
    private static readonly Guid FileOpenDialog = new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");

    internal static string Show(IntPtr owner, string initial)
    {
        var dialog = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOpenDialog));
        IShellItem start = null, selected = null;
        try
        {
            dialog.SetOptions(dialog.GetOptions() | PickFolders | ForceFileSystem | PathMustExist);
            dialog.SetTitle("Папка сохранения");
            Guid iid = typeof(IShellItem).GUID;
            if (Directory.Exists(initial) && SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out start) == 0)
                dialog.SetFolder(start);
            int result = dialog.Show(owner);
            if (result == unchecked((int)0x800704C7)) return null;
            Marshal.ThrowExceptionForHR(result);
            selected = dialog.GetResult();
            return selected.GetDisplayName(0x80058000);
        }
        finally
        {
            if (selected != null) Marshal.ReleaseComObject(selected);
            if (start != null) Marshal.ReleaseComObject(start);
            Marshal.ReleaseComObject(dialog);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("42F85136-DB7E-439C-85F1-E4075D135FC8")]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes();
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint flags);
        uint GetOptions();
        void SetDefaultFolder();
        void SetFolder(IShellItem item);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName();
        void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel();
        void SetFileNameLabel();
        IShellItem GetResult();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint nameType);
    }
}
