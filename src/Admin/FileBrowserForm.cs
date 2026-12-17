using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OfficeConnect.Admin
{
    /// <summary>Browse an employee PC's drives and folders; download and upload files.</summary>
    sealed class FileBrowserForm : ThemedForm
    {
        readonly MainForm main;
        readonly PcTile tile;
        readonly TextField pathBox;
        readonly ThemedList list;
        readonly Card listCard;
        readonly GlassGroup gNav, gTransfer;
        readonly Label titleLabel, status;
        readonly CapsuleProgress progress;
        AgentClient client;
        string current = "";
        string desktop, fromAdmin, outbox;
        // Off: the employee's own permissions (their files, nothing of Windows itself). On: the whole computer as
        // SYSTEM, after the admin confirms. Only Windows agents make the difference; Macs and phones always use the employee's.
        bool wholeComputer;
        GButton accessButton;

        string RootName { get { return tile.IsMacPc ? "This Mac" : tile.IsAndroidPc ? "This phone" : "This PC"; } }

        public FileBrowserForm(MainForm main, PcTile tile)
        {
            this.main = main;
            this.tile = tile;
            Text = "Files on " + tile.DisplayName + " – " + Const.Product;
            Size = UiUtil.S(960, 680);
            MinimumSize = UiUtil.S(700, 440);
            StartPosition = FormStartPosition.CenterScreen;

            titleLabel = new TextLabel("Files on " + tile.DisplayName, Theme.Title, false);
            status = new TextLabel("Connecting…", Theme.Label, true);
            progress = new CapsuleProgress { Visible = false, Width = UiUtil.S(200) };

            gNav = new GlassGroup();
            gNav.AddIcon(Ico.Up, "Up one folder (Backspace)", delegate { GoUp(); });
            gNav.AddButton(RootName, tile.IsAndroidPc ? Ico.Phone : Ico.Pc, delegate { Navigate(""); }, tile.IsAndroidPc ? "All storage on the phone" : "All drives");
            gNav.AddButton(tile.IsAndroidPc ? "OfficeSight folder" : "Desktop", Ico.Desktop, delegate { if (desktop != null) Navigate(desktop); },
                tile.IsAndroidPc ? "Download › OfficeSight on the phone" : "The employee's desktop");
            gNav.AddButton("Send to Admin", Ico.Inbox, delegate { if (outbox != null) Navigate(outbox); }, "Files the employee left for you");
            gNav.AddIcon(Ico.Refresh, "Refresh", delegate { Navigate(current); });

            gTransfer = new GlassGroup();
            gTransfer.AddButton("Download", Ico.Download, delegate { DownloadSelected(); }, "Copy the selected files to this PC");
            gTransfer.AddButton("Upload here", Ico.Upload, delegate { UploadHere(); }, "Copy files from this PC into the open folder");
            if (!tile.IsMacPc && !tile.IsAndroidPc)
                accessButton = gTransfer.AddButton("Employee's access", Ico.Shield, delegate { ToggleAccess(); },
                    "Files are opened with the signed-in employee's permissions. Click for the whole computer.");

            pathBox = new TextField { Hint = "Folder path" };
            pathBox.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Navigate(pathBox.Text.Trim() == RootName ? "" : pathBox.Text.Trim()); } };
            pathBox.Box.AccessibleName = "Folder path. Type a path and press Enter.";

            listCard = new Card { Padding = new Padding(Sp.X8) };
            list = new ThemedList { Dock = DockStyle.Fill, HideSelection = false, MultiSelect = true, AccessibleName = "Files and folders" };
            list.Columns.Add("Name", UiUtil.S(420));
            list.Columns.Add("Size", UiUtil.S(100), HorizontalAlignment.Right);
            list.Columns.Add("Modified", UiUtil.S(180));
            list.Columns.Add("Type", UiUtil.S(90));
            list.DoubleClick += delegate { OpenSelected(); };
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) OpenSelected();
                else if (e.KeyCode == Keys.Back) GoUp();
            };
            listCard.Controls.Add(list);

            Controls.Add(titleLabel);
            Controls.Add(status);
            Controls.Add(progress);
            Controls.Add(gNav);
            Controls.Add(gTransfer);
            Controls.Add(pathBox);
            Controls.Add(listCard);
            DoLayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            DoLayout();
        }

        void DoLayout()
        {
            if (listCard == null) return;
            int m = Glass.ShadowMargin(Glass.Size.Small);
            int edge = Sp.X16, gap = Sp.X12, cw = ClientSize.Width;
            int glassH = gNav.Height - 2 * m;
            titleLabel.Location = new Point(Sp.X24, edge);
            status.Location = new Point(Sp.X24, titleLabel.Bottom);
            progress.Location = new Point(status.Right + Sp.X12, status.Top + (status.Height - progress.Height) / 2);
            int y = status.Bottom + Sp.X12;
            gNav.Location = new Point(edge - m, y - m);
            int transferW = gTransfer.Width - 2 * m;
            bool fits = edge + gNav.Width - 2 * m + gap + transferW + edge <= cw;
            if (fits) gTransfer.Location = new Point(cw - edge - transferW - m, y - m);
            else { y += glassH + Sp.X8; gTransfer.Location = new Point(edge - m, y - m); }
            y += glassH + Sp.X12;
            pathBox.Bounds = new Rectangle(edge, y, cw - 2 * edge, UiUtil.S(40));
            y = pathBox.Bottom + Sp.X12;
            listCard.Bounds = new Rectangle(edge, y, cw - 2 * edge, Math.Max(UiUtil.S(80), ClientSize.Height - y - edge));
            int nameW = listCard.Width - 2 * Sp.X8 - UiUtil.S(100 + 180 + 90) - SystemInformation.VerticalScrollBarWidth - UiUtil.S(4);
            if (list.Columns.Count > 0) list.Columns[0].Width = Math.Max(UiUtil.S(160), nameW);
        }

        void SetStatus(string text)
        {
            status.Text = text;
            DoLayout();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            SetBusy(true, "Connecting to " + tile.DisplayName + "…");
            try
            {
                client = await Task.Run(() => main.OpenConnection(tile));
                var p = await Task.Run(() => client.Request(new Msg("paths")));
                desktop = Empty(p.Get("desktop"));
                fromAdmin = Empty(p.Get("fromAdmin"));
                outbox = Empty(p.Get("outbox"));
                SetBusy(false, "");
                Navigate(desktop ?? "");
            }
            catch (Exception ex)
            {
                SetBusy(false, "Couldn't connect. " + ex.Message);
                Toast.Show(this, "Couldn't connect to " + tile.DisplayName + ". Is it switched on?", Status.Urgent);
            }
        }

        static string Empty(string s) { return string.IsNullOrEmpty(s) ? null : s; }

        void SetBusy(bool busy, string text)
        {
            gNav.Enabled = !busy;
            gTransfer.Enabled = !busy;
            pathBox.Enabled = !busy;
            list.Enabled = !busy;
            if (!busy) progress.Visible = false;
            SetStatus(text);
        }

        async void Navigate(string path)
        {
            if (client == null) return;
            SetBusy(true, "Opening…");
            try
            {
                var entries = await Task.Run(() => client.List(path, !wholeComputer));
                current = path;
                pathBox.Text = path == "" ? RootName : path;
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var en in entries.OrderByDescending(x => x.IsDir).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var item = new ListViewItem(en.Name);
                    item.SubItems.Add(en.IsDir ? "" : UiUtil.FormatSize(en.Size));
                    item.SubItems.Add(en.Modified == DateTime.MinValue ? "" : en.Modified.ToString("d MMM yyyy, HH:mm"));
                    item.SubItems.Add(en.IsDir ? (path == "" ? (en.Name.StartsWith("/") ? "Disk" : "Drive") : "Folder") : RemotePath.Extension(en.Name).ToUpperInvariant());
                    item.Tag = en;
                    if (en.IsDir) ThemedList.MarkLink(item);
                    list.Items.Add(item);
                }
                list.EndUpdate();
                SetBusy(false, entries.Count == 0 ? "This folder is empty" : entries.Count + " item" + (entries.Count == 1 ? "" : "s"));
                list.Focus();
            }
            catch (Exception ex)
            {
                SetBusy(false, "Couldn't open " + (path == "" ? "the drive list" : path));
                Toast.Show(this, "Couldn't open that folder. " + ex.Message, Status.Urgent);
            }
        }

        string Combine(string name) { return RemotePath.Join(current, name); }

        void OpenSelected()
        {
            if (list.SelectedItems.Count != 1) return;
            var en = (RemoteEntry)list.SelectedItems[0].Tag;
            if (en.IsDir) Navigate(Combine(en.Name));
        }

        void GoUp()
        {
            if (current == "") return;
            Navigate(RemotePath.Parent(current));
        }

        void ToggleAccess()
        {
            if (!wholeComputer && !Ask.Confirm(this, "Open the whole computer?",
                "Files will be read and written as Windows itself (SYSTEM): every user's files and the system folders, and uploads can replace programs. " +
                "Use this only for IT work. Everything you do is written to the audit log on both computers.", "Open whole computer", true)) return;
            wholeComputer = !wholeComputer;
            accessButton.Text = wholeComputer ? "Whole computer" : "Employee's access";
            accessButton.Tooltip = wholeComputer ? "Files are opened as SYSTEM. Click to go back to the employee's permissions."
                                                 : "Files are opened with the signed-in employee's permissions. Click for the whole computer.";
            accessButton.AutoWidth();
            gTransfer.Relayout();
            PerformLayout();
            main.Settings.Log.Write((wholeComputer ? "Opened the whole computer in the file window for " : "Back to the employee's access in the file window for ") + tile.DisplayName);
            Navigate(current);
        }

        async void DownloadSelected()
        {
            var files = list.SelectedItems.Cast<ListViewItem>().Select(i => (RemoteEntry)i.Tag).Where(x => !x.IsDir).ToList();
            if (files.Count == 0) { Toast.Show(this, "Select one or more files first. Whole folders can't be downloaded.", Status.Info); return; }
            string target;
            using (var fb = new FolderBrowserDialog { Description = "Save the files to:", SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) })
            {
                if (fb.ShowDialog(this) != DialogResult.OK) return;
                target = fb.SelectedPath;
            }
            bool ok = await RunTransfers(files.Select(f => f.Name).ToList(), "Downloading", "Downloaded", (name, report) =>
            {
                string local = Transfers.UniqueLocalPath(LocalFiles.SafeChildPath(target, name));   // never trust the name as a path
                client.Download(Combine(name), local, !wholeComputer, report);
                main.Settings.Log.Write("Downloaded " + Combine(name) + " from " + tile.DisplayName + " → " + local);
            });
            if (ok) MainForm.OpenFolder(target);
        }

        async void UploadHere()
        {
            if (current == "") { Toast.Show(this, "Open a folder first, then upload into it.", Status.Info); return; }
            string[] files;
            using (var ofd = new OpenFileDialog { Multiselect = true, Title = "Choose files to upload to " + current })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                files = ofd.FileNames;
            }
            await RunTransfers(files.ToList(), "Uploading", "Uploaded", (local, report) =>
            {
                string saved = client.Upload(local, Combine(Path.GetFileName(local)), !wholeComputer, report);
                main.Settings.Log.Write("Uploaded " + local + " to " + tile.DisplayName + " → " + saved);
            });
            Navigate(current);
        }

        async Task<bool> RunTransfers(List<string> items, string verb, string doneVerb, Action<string, Action<long, long>> work)
        {
            SetBusy(true, "");
            progress.Visible = true;
            int done = 0;
            string error = null;
            foreach (var item in items)
            {
                string name = Path.GetFileName(item);
                SetStatus(verb + " " + name + " (" + (done + 1) + " of " + items.Count + ")");
                progress.Value = 0;
                try
                {
                    await Task.Run(() => work(item, (cur, total) =>
                    {
                        int pct = total <= 0 ? 100 : (int)(cur * 100 / total);
                        try { BeginInvoke((Action)(() => progress.Value = pct)); } catch { }
                    }));
                    done++;
                }
                catch (Exception ex)
                {
                    error = name + ": " + ex.Message;
                    break;
                }
            }
            string summary = doneVerb + " " + done + " file" + (done == 1 ? "" : "s");
            SetBusy(false, error == null ? summary : "Stopped. " + error);
            Toast.Show(this, error == null ? summary : "Stopped after " + done + ". " + error, error == null ? Status.Success : Status.Urgent);
            return error == null;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (client != null) client.Close();
            base.OnFormClosed(e);
        }
    }

    static class Transfers
    {
        public static string SafeName(string s) { return LocalFiles.SafeFileName(s); }

        public static string UniqueLocalPath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path), name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string p = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(p)) return p;
            }
        }

        /// <summary>Sends files into the employee's Desktop\From Admin folder, with a progress window.</summary>
        public static void SendFiles(IWin32Window owner, PcTile tile)
        {
            string[] files;
            using (var ofd = new OpenFileDialog { Multiselect = true, Title = "Choose files to send to " + tile.DisplayName })
            {
                if (ofd.ShowDialog(owner) != DialogResult.OK) return;
                files = ofd.FileNames;
            }
            var main = (MainForm)Application.OpenForms.Cast<Form>().First(f => f is MainForm);
            new SendProgressForm(main, new List<PcTile> { tile }, files).Show(owner);
        }
    }

    /// <summary>Sends files into Desktop\From Admin on one or more PCs, with progress.</summary>
    sealed class SendProgressForm : DialogForm
    {
        readonly MainForm main;
        readonly List<PcTile> targets;
        readonly string[] files;
        readonly Label label;
        readonly CapsuleProgress bar;
        readonly GButton close;
        readonly Badge badge;

        public SendProgressForm(MainForm main, List<PcTile> targets, string[] files)
            : base(targets.Count == 1 ? "Sending to " + targets[0].DisplayName : "Sending to " + targets.Count + " PCs", 460)
        {
            this.main = main;
            this.targets = targets;
            this.files = files;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = true;
            AddHeading(Text, Ico.Send, Status.Info);
            badge = (Badge)Controls[0];
            label = AddText("Connecting…\n\n");
            label.Tag = "muted";
            bar = AddControl(new CapsuleProgress(), Sp.X8);
            close = AddAction("Close", ButtonKind.Tonal, DialogResult.Cancel, delegate { Close(); });
            close.Enabled = false;
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var failed = new List<string>();
            int pcsDone = 0;
            foreach (var tile in targets)
            {
                AgentClient c = null;
                try
                {
                    label.Text = "Connecting to " + tile.DisplayName + "…";
                    c = await Task.Run(() => main.OpenConnection(tile));
                    var p = await Task.Run(() => c.Request(new Msg("paths")));
                    string dest = p.Get("fromAdmin");
                    if (string.IsNullOrEmpty(dest)) throw new InvalidOperationException("nobody is signed in");
                    for (int i = 0; i < files.Length; i++)
                    {
                        string f = files[i];
                        string name = Path.GetFileName(f);
                        label.Text = tile.DisplayName + ": sending " + name + " (" + (i + 1) + " of " + files.Length + ")";
                        bar.Value = 0;
                        var client = c;
                        await Task.Run(() => client.Upload(f, RemotePath.Join(dest, name), true, (cur, total) =>
                        {
                            int pct = total <= 0 ? 100 : (int)(cur * 100 / total);
                            try { BeginInvoke((Action)(() => bar.Value = pct)); } catch { }
                        }));
                        main.Settings.Log.Write("Sent " + f + " to " + tile.DisplayName);
                    }
                    pcsDone++;
                }
                catch (Exception ex)
                {
                    failed.Add(tile.DisplayName + " (" + ex.Message + ")");
                }
                finally
                {
                    if (c != null) c.Close();
                }
            }
            bar.Value = 100;
            if (failed.Count == 0)
            {
                label.Text = "Sent " + files.Length + " file" + (files.Length == 1 ? "" : "s") + " to " + (targets.Count == 1 ? targets[0].DisplayName : pcsDone + " PCs") +
                             ". They are in the “" + Const.FromAdminFolder + "” folder on the desktop.";
                badge.Status = Status.Success;
            }
            else
            {
                label.Text = "Sent to " + pcsDone + " PC(s). Didn't reach: " + string.Join("; ", failed);
                label.Tag = null;
                label.ForeColor = Palette.Readable(Theme.C.Error, Theme.C.SurfaceHigh, 4.5);
                badge.Status = Status.Caution;
            }
            badge.Invalidate();
            close.Enabled = true;
            close.Kind = ButtonKind.Tinted;
            AcceptButton = close;
            close.Focus();
        }
    }
}
