// Finestra "Confronta cartelle": mostra, per una coppia di backup, quali file sono uguali,
// diversi o presenti solo nell'origine o solo nella destinazione. .NET Framework 4.x, C# 5.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace TrovaDuplicati
{
    enum CompareStatus { Equal = 0, Different = 1, OnlySource = 2, OnlyDest = 3 }

    class CompareRow
    {
        public string Rel;
        public CompareStatus Status;
        public long SrcSize = -1, DstSize = -1;
        public DateTime SrcDate = DateTime.MinValue, DstDate = DateTime.MinValue; // UTC
        public string SrcLocal, DstLocal;
    }

    class CompareResult
    {
        public List<CompareRow> Rows = new List<CompareRow>();
        public List<string> Errors = new List<string>();
        public string Fatal;
        public bool DeviceInvolved;
    }

    class CompareForm : Form
    {
        static readonly string[] StatusNames = { "Uguale", "Diverso", "Solo in origine", "Solo in destinazione" };
        static readonly Color[] StatusColors =
        {
            Color.FromArgb(222, 242, 222),  // uguale: verde
            Color.FromArgb(255, 232, 196),  // diverso: arancione
            Color.FromArgb(214, 230, 252),  // solo in origine: azzurro
            Color.FromArgb(250, 220, 220),  // solo in destinazione: rosso
        };

        readonly string source, dest;
        readonly Func<int, int> S;
        ListView lv;
        CheckBox[] filters = new CheckBox[4];
        TextBox txtSearch;
        Label lblRule, lblStatus;
        ProgressBar progress;
        Button btnRefresh, btnBackup, btnExport, btnClose;
        BackgroundWorker worker;
        List<CompareRow> rows = new List<CompareRow>();
        List<CompareRow> view = new List<CompareRow>();
        int sortColumn = 0;
        bool sortAsc = true;
        bool closeWhenDone;

        public bool BackupRequested { get; private set; }

        public CompareForm(string source, string dest, Func<int, int> scale)
        {
            this.source = PathUtil.Clean(source);
            this.dest = PathUtil.Clean(dest);
            S = scale;
            Text = "Confronta cartelle";
            Font = new Font("Segoe UI", 9F);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = new Size(S(1100), S(700));
            MinimumSize = new Size(S(700), S(400));
            BuildUi();

            worker = new BackgroundWorker();
            worker.WorkerReportsProgress = true;
            worker.WorkerSupportsCancellation = true;
            worker.DoWork += Worker_DoWork;
            worker.ProgressChanged += delegate(object s, ProgressChangedEventArgs e) { lblStatus.Text = e.UserState as string ?? ""; };
            worker.RunWorkerCompleted += Worker_Completed;

            Shown += delegate { StartCompare(); };
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (worker.IsBusy)
                {
                    closeWhenDone = true;
                    worker.CancelAsync();
                    lblStatus.Text = "Annullamento in corso...";
                    e.Cancel = true;
                }
            };
        }

        Button MakeButton(string text, int width)
        {
            Button b = new Button();
            b.Text = text;
            b.Width = S(width);
            b.Height = S(30);
            b.Margin = new Padding(S(3));
            b.UseVisualStyleBackColor = true;
            return b;
        }

        void BuildUi()
        {
            // Intestazione con i due percorsi
            TableLayoutPanel head = new TableLayoutPanel();
            head.Dock = DockStyle.Top;
            head.AutoSize = true;
            head.ColumnCount = 2;
            head.Padding = new Padding(S(8), S(8), S(8), S(2));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddHeadRow(head, "Origine:", source);
            AddHeadRow(head, "Destinazione:", dest);

            // Filtri
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top;
            bar.AutoSize = true;
            bar.Padding = new Padding(S(6), S(2), S(6), S(2));
            Label lf = new Label();
            lf.Text = "Mostra:";
            lf.AutoSize = true;
            lf.Margin = new Padding(S(3), S(8), S(3), S(3));
            bar.Controls.Add(lf);
            for (int i = 0; i < 4; i++)
            {
                CheckBox c = new CheckBox();
                c.Text = StatusNames[i];
                c.Checked = true;
                c.AutoSize = true;
                c.BackColor = StatusColors[i];
                c.Padding = new Padding(S(4), S(2), S(4), S(2));
                c.Margin = new Padding(S(3), S(4), S(3), S(3));
                c.CheckedChanged += delegate { ApplyFilter(); };
                filters[i] = c;
                bar.Controls.Add(c);
            }
            Label ls = new Label();
            ls.Text = "Cerca:";
            ls.AutoSize = true;
            ls.Margin = new Padding(S(18), S(8), S(3), S(3));
            bar.Controls.Add(ls);
            txtSearch = new TextBox();
            txtSearch.Width = S(200);
            txtSearch.Margin = new Padding(S(3), S(5), S(3), S(3));
            txtSearch.TextChanged += delegate { ApplyFilter(); };
            bar.Controls.Add(txtSearch);

            lblRule = new Label();
            lblRule.Dock = DockStyle.Top;
            lblRule.Height = S(22);
            lblRule.Padding = new Padding(S(10), 0, 0, 0);
            lblRule.ForeColor = SystemColors.GrayText;
            lblRule.TextAlign = ContentAlignment.MiddleLeft;

            // Elenco
            lv = new ListView();
            lv.Dock = DockStyle.Fill;
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.HideSelection = false;
            lv.VirtualMode = true;
            lv.Columns.Add("File", S(380));
            lv.Columns.Add("Stato", S(130));
            lv.Columns.Add("Dimensione origine", S(115), HorizontalAlignment.Right);
            lv.Columns.Add("Modificato origine", S(125));
            lv.Columns.Add("Dimensione destinazione", S(140), HorizontalAlignment.Right);
            lv.Columns.Add("Modificato destinazione", S(140));
            lv.RetrieveVirtualItem += Lv_RetrieveVirtualItem;
            lv.ColumnClick += delegate(object s, ColumnClickEventArgs e)
            {
                if (e.Column == sortColumn) sortAsc = !sortAsc; else { sortColumn = e.Column; sortAsc = true; }
                ApplyFilter();
            };
            lv.DoubleClick += delegate { ShowSelectedInExplorer(); };

            Panel listHolder = new Panel();
            listHolder.Dock = DockStyle.Fill;
            listHolder.Padding = new Padding(S(8), S(2), S(8), S(2));
            listHolder.Controls.Add(lv);

            // Pulsanti e stato
            FlowLayoutPanel actions = new FlowLayoutPanel();
            actions.Dock = DockStyle.Bottom;
            actions.AutoSize = true;
            actions.Padding = new Padding(S(6), S(4), S(6), S(6));
            btnRefresh = MakeButton("Aggiorna", 100);
            btnRefresh.Click += delegate { StartCompare(); };
            btnBackup = MakeButton("Copia nella destinazione i file mancanti e diversi", 330);
            btnBackup.Click += delegate
            {
                BackupRequested = true;
                Close();
            };
            btnExport = MakeButton("Esporta elenco...", 140);
            btnExport.Click += delegate { Export(); };
            btnClose = MakeButton("Chiudi", 90);
            btnClose.Click += delegate { Close(); };
            progress = new ProgressBar();
            progress.Style = ProgressBarStyle.Marquee;
            progress.Width = S(120);
            progress.Height = S(18);
            progress.Margin = new Padding(S(10), S(9), S(3), S(3));
            progress.Visible = false;
            lblStatus = new Label();
            lblStatus.AutoSize = true;
            lblStatus.Margin = new Padding(S(6), S(10), S(3), S(3));
            actions.Controls.Add(btnRefresh);
            actions.Controls.Add(btnBackup);
            actions.Controls.Add(btnExport);
            actions.Controls.Add(btnClose);
            actions.Controls.Add(progress);
            actions.Controls.Add(lblStatus);
            CancelButton = btnClose;

            Controls.Add(listHolder);
            Controls.Add(lblRule);
            Controls.Add(bar);
            Controls.Add(head);
            Controls.Add(actions);
        }

        void AddHeadRow(TableLayoutPanel t, string label, string path)
        {
            Label a = new Label();
            a.Text = label;
            a.AutoSize = true;
            a.Font = new Font(Font, FontStyle.Bold);
            a.Margin = new Padding(S(2));
            Label b = new Label();
            b.Text = path;
            b.AutoSize = true;
            b.Margin = new Padding(S(2));
            t.Controls.Add(a);
            t.Controls.Add(b);
        }

        // ---------------- Confronto (in background) ----------------

        void StartCompare()
        {
            if (worker.IsBusy) return;
            SetBusy(true);
            lblStatus.Text = "Lettura delle cartelle...";
            worker.RunWorkerAsync();
        }

        void SetBusy(bool busy)
        {
            btnRefresh.Enabled = btnBackup.Enabled = btnExport.Enabled = !busy;
            progress.Visible = busy;
        }

        void Worker_DoWork(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker w = (BackgroundWorker)sender;
            CompareResult res = new CompareResult();
            e.Result = res;
            DeviceFs.RunSta(delegate
            {
                res.DeviceInvolved = DeviceFs.IsDevicePath(source) || DeviceFs.IsDevicePath(dest);
                Stopwatch sw = Stopwatch.StartNew();
                long last = -1000;

                FolderListing sl = FolderListing.Read(source, w, res.Errors, delegate(int n)
                {
                    if (sw.ElapsedMilliseconds - last < 200) return;
                    last = sw.ElapsedMilliseconds;
                    w.ReportProgress(0, string.Format("Lettura dell'origine: {0} file trovati...", n));
                });
                if (w.CancellationPending) { e.Cancel = true; return; }
                if (!sl.Exists)
                {
                    res.Fatal = DeviceFs.IsDevicePath(source) ? DeviceFs.NotFoundMessage(source) : "La cartella di origine non esiste:\n" + source;
                    return;
                }
                FolderListing dl = FolderListing.Read(dest, w, res.Errors, delegate(int n)
                {
                    if (sw.ElapsedMilliseconds - last < 200) return;
                    last = sw.ElapsedMilliseconds;
                    w.ReportProgress(0, string.Format("Lettura della destinazione: {0} file trovati...", n));
                });
                if (w.CancellationPending) { e.Cancel = true; return; }
                if (!dl.Exists && DeviceFs.IsDevicePath(dest))
                {
                    res.Fatal = DeviceFs.NotFoundMessage(dest);
                    return;
                }

                foreach (FileEntry fs in sl.Files.Values)
                {
                    CompareRow r = new CompareRow();
                    r.Rel = fs.Rel;
                    r.SrcSize = fs.Size;
                    r.SrcDate = fs.ModifiedUtc;
                    r.SrcLocal = fs.LocalPath;
                    FileEntry fd;
                    if (dl.Files.TryGetValue(fs.Rel, out fd))
                    {
                        r.DstSize = fd.Size;
                        r.DstDate = fd.ModifiedUtc;
                        r.DstLocal = fd.LocalPath;
                        r.Status = FileCompare.Same(fs, fd, res.DeviceInvolved) ? CompareStatus.Equal : CompareStatus.Different;
                    }
                    else r.Status = CompareStatus.OnlySource;
                    res.Rows.Add(r);
                }
                foreach (FileEntry fd in dl.Files.Values)
                {
                    if (sl.Files.ContainsKey(fd.Rel)) continue;
                    CompareRow r = new CompareRow();
                    r.Rel = fd.Rel;
                    r.DstSize = fd.Size;
                    r.DstDate = fd.ModifiedUtc;
                    r.DstLocal = fd.LocalPath;
                    r.Status = CompareStatus.OnlyDest;
                    res.Rows.Add(r);
                }
            });
        }

        void Worker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            SetBusy(false);
            if (closeWhenDone) { Close(); return; }
            if (e.Error != null)
            {
                lblStatus.Text = "Errore durante il confronto.";
                MessageBox.Show(this, "Si è verificato un errore:\n\n" + e.Error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (e.Cancelled) { lblStatus.Text = "Confronto annullato."; return; }
            CompareResult r = (CompareResult)e.Result;
            if (r.Fatal != null)
            {
                rows = new List<CompareRow>();
                ApplyFilter();
                lblStatus.Text = "Confronto non riuscito.";
                MessageBox.Show(this, r.Fatal, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            rows = r.Rows;
            lblRule.Text = r.DeviceInvolved
                ? "Con un telefono i file sono considerati uguali se hanno lo stesso nome e la stessa dimensione."
                : "I file sono considerati uguali se hanno lo stesso nome, la stessa dimensione e la stessa data di modifica.";
            int[] counts = new int[4];
            foreach (CompareRow row in rows) counts[(int)row.Status]++;
            for (int i = 0; i < 4; i++) filters[i].Text = string.Format("{0} ({1})", StatusNames[i], counts[i].ToString("N0"));
            ApplyFilter();
            string summary = string.Format("{0} file in totale", rows.Count.ToString("N0"));
            if (r.Errors.Count > 0) summary += string.Format("  ·  {0} cartelle non leggibili (es. {1})", r.Errors.Count, r.Errors[0]);
            if (counts[1] == 0 && counts[2] == 0 && rows.Count > 0) summary += "  ·  La destinazione contiene già tutti i file dell'origine.";
            lblStatus.Text = summary;
        }

        // ---------------- Visualizzazione ----------------

        void ApplyFilter()
        {
            string q = txtSearch.Text.Trim();
            IEnumerable<CompareRow> v = rows.Where(r => filters[(int)r.Status].Checked);
            if (q.Length > 0) v = v.Where(r => r.Rel.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            List<CompareRow> list = v.ToList();
            Comparison<CompareRow> cmp = Comparer();
            list.Sort(delegate(CompareRow a, CompareRow b)
            {
                int c = cmp(a, b);
                if (c == 0) c = string.Compare(a.Rel, b.Rel, StringComparison.OrdinalIgnoreCase);
                return sortAsc ? c : -c;
            });
            view = list;
            lv.VirtualListSize = 0;
            lv.VirtualListSize = view.Count;
            lv.Invalidate();
        }

        Comparison<CompareRow> Comparer()
        {
            switch (sortColumn)
            {
                case 1: return (a, b) => a.Status.CompareTo(b.Status);
                case 2: return (a, b) => a.SrcSize.CompareTo(b.SrcSize);
                case 3: return (a, b) => a.SrcDate.CompareTo(b.SrcDate);
                case 4: return (a, b) => a.DstSize.CompareTo(b.DstSize);
                case 5: return (a, b) => a.DstDate.CompareTo(b.DstDate);
                default: return (a, b) => string.Compare(a.Rel, b.Rel, StringComparison.OrdinalIgnoreCase);
            }
        }

        void Lv_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            CompareRow r = e.ItemIndex >= 0 && e.ItemIndex < view.Count ? view[e.ItemIndex] : null;
            ListViewItem it = new ListViewItem(r == null ? "" : r.Rel);
            if (r != null)
            {
                it.SubItems.Add(StatusNames[(int)r.Status]);
                it.SubItems.Add(SizeText(r.SrcSize));
                it.SubItems.Add(DateText(r.SrcDate));
                it.SubItems.Add(SizeText(r.DstSize));
                it.SubItems.Add(DateText(r.DstDate));
                it.BackColor = StatusColors[(int)r.Status];
            }
            else
            {
                for (int i = 0; i < 5; i++) it.SubItems.Add("");
            }
            e.Item = it;
        }

        static string SizeText(long bytes)
        {
            if (bytes < 0) return "";
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("N0") + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("N1") + " MB";
            return (mb / 1024.0).ToString("N2") + " GB";
        }

        static string DateText(DateTime utc)
        {
            return utc == DateTime.MinValue ? "" : utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
        }

        void ShowSelectedInExplorer()
        {
            if (lv.SelectedIndices.Count == 0) return;
            int idx = lv.SelectedIndices[0];
            if (idx < 0 || idx >= view.Count) return;
            CompareRow r = view[idx];
            string path = r.SrcLocal ?? r.DstLocal;
            if (path == null)
            {
                MessageBox.Show(this, "Il file si trova sul telefono: aprilo da Esplora file.\n\n" +
                    PathUtil.Join(r.Status == CompareStatus.OnlyDest ? dest : source, r.Rel),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void Export()
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Title = "Esporta elenco del confronto";
                d.Filter = "File CSV per Excel (*.csv)|*.csv";
                d.FileName = "confronto-cartelle.csv";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("Origine;" + Csv(source));
                    sb.AppendLine("Destinazione;" + Csv(dest));
                    sb.AppendLine();
                    sb.AppendLine("File;Stato;Dimensione origine (byte);Modificato origine;Dimensione destinazione (byte);Modificato destinazione");
                    foreach (CompareRow r in view)
                    {
                        sb.Append(Csv(r.Rel)).Append(';')
                          .Append(StatusNames[(int)r.Status]).Append(';')
                          .Append(r.SrcSize < 0 ? "" : r.SrcSize.ToString()).Append(';')
                          .Append(DateText(r.SrcDate)).Append(';')
                          .Append(r.DstSize < 0 ? "" : r.DstSize.ToString()).Append(';')
                          .Append(DateText(r.DstDate)).AppendLine();
                    }
                    File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true));
                    lblStatus.Text = string.Format("Esportati {0} file in {1}", view.Count.ToString("N0"), d.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Impossibile salvare il file:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        static string Csv(string s)
        {
            if (s.IndexOfAny(new[] { ';', '"', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}
