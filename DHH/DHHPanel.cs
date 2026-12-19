#if !LIB
// DHHPanel - built-in DHHPlanner plugin, compiled into MissionPlanner.exe (found by PluginLoader.InitPlugin "self"). Desktop only (guarded by !LIB).
// Tab "DHH" trong Flight Data: ho so may bay va checklist truoc bay (chi doc telemetry, khong gui lenh nao toi may bay).
// Doc ho so may bay tu thu muc do nguoi dung chon (luu theo ten may), mac dinh <UserDataDir>\dhh-aircraft\*\profile.json hoac <RunningDir>\dhh-aircraft\ (di kem ung dung).
//
// Quy tac EKF (check "ekf"): dat khi da nhan EKF_STATUS_REPORT (cs.ekfflags != 0) va cs.ekfstatus < 0.5.
// cs.ekfstatus = max(variance) va HUD cua MP to vang khi > 0.5, do khi > 0.8; ta dung nguong vang lam ranh gioi "dat".

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Controls;
using MissionPlanner.Utilities;
using Newtonsoft.Json.Linq;

namespace DHH.Planner
{
    public class DHHPanelPlugin : MissionPlanner.Plugin.Plugin
    {
        private TabPage tab;
        private DHHControl ui;

        public override string Name { get { return "DHHPanel"; } }
        public override string Version { get { return "0.1.0"; } }
        public override string Author { get { return "DHH RC Lab"; } }
        public override float loopratehz { get { return 2; } set { } }

        public override bool Init()
        {
            return true;
        }

        public override bool Loaded()
        {
            try
            {
                ui = new DHHControl();
                ui.Dock = DockStyle.Fill;

                tab = new TabPage();
                tab.Name = "tabDHH";
                tab.Text = "DHH";
                tab.Controls.Add(ui);

                // Ap theme khi ui con nam trong tab: ThemedTabStrip.AddTab se dua control ra khoi tab khi updateDisplayView chay
                ThemeManager.ApplyThemeTo(tab);
                Host.MainForm.FlightData.TabListOriginal.Add(tab);
                // Plugin nap sau khi FlightData da dung tab: dung lai danh sach tab hien thi tu TabListOriginal (khong Insert truc tiep -> khong trung tab)
                RefreshFlightDataTabs();

                ui.LoadProfilesSafe();
            }
            catch (Exception ex)
            {
                DHHControl.Log("Loaded", ex);
            }
            return true;
        }

        private void RefreshFlightDataTabs()
        {
            try
            {
                var form = Host.MainForm;
                if (form.InvokeRequired)
                    form.BeginInvoke((Action)(() => form.FlightData.updateDisplayView()));
                else
                    form.FlightData.updateDisplayView();
            }
            catch (Exception ex)
            {
                DHHControl.Log("RefreshFlightDataTabs", ex);
            }
        }

        public override bool Loop()
        {
            try
            {
                if (ui == null || ui.IsDisposed || !ui.IsHandleCreated)
                    return true;
                ui.LoopTick();
            }
            catch (Exception ex)
            {
                DHHControl.Log("Loop", ex);
            }
            return true;
        }

        public override bool Exit()
        {
            try { if (ui != null) ui.Shutdown(); } catch { }
            return true;
        }
    }

    // ------------------------------------------------------------------ du lieu

    internal class CheckItem
    {
        public string Id, Type, Check, Text;
        public bool Implicit;
        public bool IsAuto { get { return string.Equals(Type, "auto", StringComparison.OrdinalIgnoreCase); } }
    }

    internal class Profile
    {
        public string Id, Name, Description, Status, FlightStatus = "", Firmware;
        // flightStatus (neu co) truoc, roi status; chi de hien thi
        public string StatusText
        {
            get { return string.Join("\r\n", new[] { FlightStatus, Status }.Where(t => !string.IsNullOrEmpty(t))); }
        }
        public bool IsDraft
        {
            get
            {
                foreach (var t in new[] { FlightStatus, Status })
                {
                    var n = (t ?? "").Normalize(NormalizationForm.FormC);
                    if (n.IndexOf("DRAFT", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("CHƯA BAY", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                return false;
            }
        }
        public Dictionary<string, double> RequireParams = new Dictionary<string, double>();
        public List<CheckItem> Items = new List<CheckItem>();
        public double CellCount = 1, CellWarnV = 3.6, MinSats = 10, MaxHdop = 1.2, MaxVibe = 30;
        public override string ToString() { return string.IsNullOrEmpty(Name) ? Id : Name; }

        public static Profile Load(string profileJsonPath)
        {
            var dir = Path.GetDirectoryName(profileJsonPath);
            var o = JObject.Parse(File.ReadAllText(profileJsonPath, Encoding.UTF8));
            var p = new Profile();
            p.Id = (string)o["id"] ?? Path.GetFileName(dir);
            p.Name = (string)o["name"] ?? p.Id;
            p.Description = (string)o["description"] ?? "";
            p.Status = (string)o["status"] ?? "";
            p.FlightStatus = (string)o["flightStatus"] ?? "";
            var m = o["match"] as JObject;
            if (m != null)
            {
                p.Firmware = (string)m["firmware"];
                var rp = m["requireParams"] as JObject;
                if (rp != null)
                    foreach (var kv in rp)
                        p.RequireParams[kv.Key] = (double)kv.Value;
            }
            var lim = o["limits"] as JObject;
            if (lim != null)
            {
                p.CellCount = D(lim, "batteryCellCount", p.CellCount);
                p.CellWarnV = D(lim, "batteryCellWarnV", p.CellWarnV);
                p.MinSats = D(lim, "minSats", p.MinSats);
                p.MaxHdop = D(lim, "maxHdop", p.MaxHdop);
                p.MaxVibe = D(lim, "maxVibe", p.MaxVibe);
            }

            var clRel = (string)o["checklist"];
            if (!string.IsNullOrEmpty(clRel))
            {
                var c = JObject.Parse(File.ReadAllText(Path.Combine(dir, clRel), Encoding.UTF8));
                var items = c["items"] as JArray;
                if (items != null)
                    foreach (JObject it in items.OfType<JObject>())
                        p.Items.Add(new CheckItem
                        {
                            Id = (string)it["id"],
                            Type = (string)it["type"] ?? "manual",
                            Check = (string)it["check"],
                            Text = (string)it["text"] ?? (string)it["id"]
                        });
            }
            // cac check an toan bat buoc: them vao neu checklist bo sot (hien thi nhu muc ngam dinh)
            var required = new[]
            {
                new[] { "profileMatch", "Hồ sơ khớp máy bay (mặc định)" },
                new[] { "prearm", "Không có lỗi PreArm (mặc định)" },
                new[] { "gps", "GPS 3D fix, đủ vệ tinh, HDOP đạt (mặc định)" },
                new[] { "ekf", "EKF ổn định (mặc định)" }
            };
            foreach (var rq in required)
            {
                if (!p.Items.Any(i => i.IsAuto && i.Check == rq[0]))
                    p.Items.Add(new CheckItem { Id = "implicit-" + rq[0], Type = "auto", Check = rq[0], Text = rq[1], Implicit = true });
            }
            return p;
        }

        private static double D(JObject o, string key, double def)
        {
            var t = o[key];
            return t == null ? def : (double)t;
        }
    }

    // Anh chup bat bien (theo quy uoc: chi gan truoc khi cong bo) cua trang thai, tao o thread nen.
    internal class Snapshot
    {
        public Profile Profile;
        public bool Connected, Fresh, Armed, PrearmOk, PrearmSeen, VibeSeen, HasAirspeed, HardOk;
        public bool Live { get { return Connected && Fresh; } }
        public byte SysId;
        public string Firmware = "";
        public double Airspeed;   // m/s
        public double GpsFix, Sats, Hdop, BattV, EkfStatus, VibeMax;
        public bool EkfSeen;
        public int ParamCount;
        public Profile AutoProfile;   // matched profile itself (not an index: the list can be replaced meanwhile)
        public bool[] AutoOk = new bool[0];
        public string[] AutoDetail = new string[0];
        public bool ProfileMatch;
        public int Tick;   // Environment.TickCount when the snapshot was built
    }

    // ------------------------------------------------------------------ UI

    internal class DHHControl : UserControl
    {
        private static readonly Color ColVtol = Color.FromArgb(0, 105, 180);
        private static readonly Color ColOk = Color.FromArgb(40, 180, 70);
        private static readonly Color ColBad = Color.FromArgb(230, 60, 50);
        private static readonly Color ColDisabled = Color.FromArgb(90, 90, 90);

        private static readonly Dictionary<string, string> Alias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "AIRSPEED_MIN", "ARSPD_FBW_MIN" }, { "ARSPD_FBW_MIN", "AIRSPEED_MIN" },
            { "AIRSPEED_MAX", "ARSPD_FBW_MAX" }, { "ARSPD_FBW_MAX", "AIRSPEED_MAX" }
        };

        // Replaced as a whole on reload (never cleared in place): the snapshot thread reads the reference once.
        private volatile List<Profile> profiles = new List<Profile>();
        private volatile Profile current;
        private Snapshot last;
        private bool userOverride, lastConnected, lastArmed, chosen;
        private int lastApplyTick;
        private System.Windows.Forms.Timer staleTimer;
        // dang ky VIBRATION / theo doi ket noi (bao ve boi subLock)
        private readonly object subLock = new object();
        private MAVLinkInterface vibeCom;
        private int vibeSub;
        private bool wasLive;
        private volatile bool vibeSeen;
        private volatile int vibeTick;
        private string loadErrors = "";
        private ProfileFolder.Choice folder = new ProfileFolder.Choice { Folder = "" };

        private ComboBox cmbProfile;
        private Label lblConn, lblProfileInfo, lblMsg, lblFolder, lblChecklist;
        private Button btnFolder, btnFolderDefault, btnFolderReload;
        private FlowLayoutPanel checkPanel;
        private readonly Dictionary<CheckItem, Control> itemControls = new Dictionary<CheckItem, Control>();
        private Button btnReset;
        private FlowLayoutPanel root;

        public DHHControl()
        {
            try
            {
                BuildUi();
                staleTimer = new System.Windows.Forms.Timer();
                staleTimer.Interval = 1000;
                staleTimer.Tick += H("staleTimer", () =>
                {
                    FinishLoad();   // picks up a finished folder read when PostUi could not deliver it
                    if (IsDisposed) return;
                    if (last != null) ApplyGating(last);
                    else UpdateFolderUi();
                    RefreshChecklist();   // a stale snapshot must turn the label to CHƯA ĐẠT
                });
                staleTimer.Start();
            }
            catch (Exception ex) { Log("BuildUi", ex); }
        }

        public static void Log(string where, Exception ex)
        {
            try { Console.WriteLine("[DHHPanel] " + where + ": " + ex); } catch { }
        }

        private EventHandler H(string name, Action a)
        {
            return (s, e) => { try { a(); } catch (Exception ex) { Log(name, ex); SetMsg("Lỗi: " + ex.Message, true); } };
        }

        private void PostUi(Action a)
        {
            try
            {
                if (IsDisposed) return;
                this.BeginInvokeIfRequired(a);
            }
            catch (Exception ex) { Log("PostUi", ex); }
        }

        private void SetMsg(string text, bool bad)
        {
            PostUi(() =>
            {
                if (IsDisposed || lblMsg == null) return;
                lblMsg.Text = text;
                lblMsg.ForeColor = bad ? ColBad : ColOk;
            });
        }

        // ---------- dung giao dien

        private GroupBox Group(string title)
        {
            var g = new GroupBox();
            g.Text = title;
            g.AutoSize = true;
            g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            g.MinimumSize = new Size(560, 0);
            g.Margin = new Padding(4, 4, 4, 8);
            // noi dung khong dock (dock + AutoSize lam GroupBox co ve 0): dat vao vung hien thi cua khung
            g.ControlAdded += (s, e) => { e.Control.Location = new Point(g.DisplayRectangle.X, g.DisplayRectangle.Y); };
            return g;
        }

        private FlowLayoutPanel Flow(FlowDirection dir)
        {
            var f = new FlowLayoutPanel();
            f.FlowDirection = dir;
            f.WrapContents = dir == FlowDirection.LeftToRight;
            f.AutoSize = true;
            f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            f.Dock = DockStyle.None;
            if (f.WrapContents) f.MaximumSize = new Size(550, 0);   // can be rong toi da de nut xuong dong
            return f;
        }

        private Label Lbl(string text, float size, bool bold)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.MaximumSize = new Size(550, 0);
            l.Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            l.Margin = new Padding(4, 2, 4, 2);
            return l;
        }

        private Button Btn(string text, int w, int h)
        {
            var b = new Button();
            b.Text = text;
            b.Size = new Size(w, h);
            b.Margin = new Padding(4);
            b.FlatStyle = FlatStyle.Flat;
            b.UseVisualStyleBackColor = false;
            b.Font = new Font("Segoe UI", 10, FontStyle.Bold);
            return b;
        }

        private void BuildUi()
        {
            SuspendLayout();
            AutoScroll = true;

            root = Flow(FlowDirection.TopDown);
            root.Dock = DockStyle.None;
            root.Location = new Point(0, 0);
            Controls.Add(root);

            // Header
            var gh = Group("Hồ sơ máy bay");
            var fh = Flow(FlowDirection.TopDown);
            cmbProfile = new ComboBox();
            cmbProfile.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbProfile.Width = 400;
            cmbProfile.Margin = new Padding(4);
            cmbProfile.SelectionChangeCommitted += H("profileCommit", () =>
            {
                userOverride = true;
                chosen = true;
                ApplyProfile(cmbProfile.SelectedItem as Profile);
            });
            lblConn = Lbl("Chưa kết nối", 10, true);
            lblProfileInfo = Lbl("", 9, false);
            lblMsg = Lbl("", 10, true);
            lblFolder = Lbl("", 9, false);
            var frow = Flow(FlowDirection.LeftToRight);
            btnFolder = Btn("Chọn thư mục...", 150, 32);
            btnFolderDefault = Btn("Mặc định", 100, 32);
            btnFolderReload = Btn("Nạp lại", 100, 32);
            btnFolder.Click += H("folderChoose", OnChooseFolder);
            btnFolderDefault.Click += H("folderDefault", OnFolderDefault);
            btnFolderReload.Click += H("folderReload", OnFolderReload);
            frow.Controls.Add(btnFolder);
            frow.Controls.Add(btnFolderDefault);
            frow.Controls.Add(btnFolderReload);
            fh.Controls.Add(lblFolder);
            fh.Controls.Add(frow);
            fh.Controls.Add(cmbProfile);
            fh.Controls.Add(lblConn);
            fh.Controls.Add(lblProfileInfo);
            fh.Controls.Add(lblMsg);
            gh.Controls.Add(fh);
            root.Controls.Add(gh);

            // Checklist
            var gc = Group("Checklist trước bay");
            var fc = Flow(FlowDirection.TopDown);
            lblChecklist = Lbl("Checklist: CHƯA ĐẠT", 12, true);
            checkPanel = Flow(FlowDirection.TopDown);
            var arow = Flow(FlowDirection.LeftToRight);
            btnReset = Btn("Đặt lại", 110, 48);
            btnReset.Click += H("reset", ResetManual);
            arow.Controls.Add(btnReset);
            fc.Controls.Add(lblChecklist);
            fc.Controls.Add(checkPanel);
            fc.Controls.Add(arow);
            gc.Controls.Add(fc);
            root.Controls.Add(gc);

            ResumeLayout(true);
            Resize += (s, e) => { };
        }

        // ---------- ho so

        // Result of reading a profile folder (built on a background thread, applied on the UI thread).
        private class LoadResult
        {
            public ProfileFolder.Choice Folder;
            public List<Profile> List = new List<Profile>();
            public string Errors = "";
            public string SaveError;   // set when the folder choice could not be written to config.xml
        }

        private volatile bool loading;      // a folder read is in flight (set and cleared on the UI thread)
        private bool everLoaded;            // the first load of the session has been applied
        private bool armedLatch;            // vehicle last seen armed; only a live disarmed reading clears it
        private LoadResult loadResult;      // handed from the background thread to the UI thread

        // Starts reading the profile folder in the background; the swap happens in FinishLoad.
        public void LoadProfilesSafe()
        {
            BeginLoad(null);
        }

        private void BeginLoad(string saveError)
        {
            try
            {
                if (loading || IsDisposed) return;
                loading = true;
                UpdateFolderUi();
                SetMsg("Đang nạp hồ sơ...", false);
                var configured = Settings.Instance[FolderSettingKey()];
                var userDir = Path.Combine(Settings.GetUserDataDirectory(), "dhh-aircraft");
                var installDir = Path.Combine(Settings.GetRunningDirectory(), "dhh-aircraft");
                Task.Run(() =>
                {
                    LoadResult r;
                    try { r = ReadProfiles(configured, userDir, installDir); }
                    catch (Exception ex)
                    {
                        Log("ReadProfiles", ex);
                        r = new LoadResult { Folder = new ProfileFolder.Choice { Folder = "", Missing = true }, Errors = "Lỗi tải hồ sơ: " + ex.Message };
                    }
                    r.SaveError = saveError;
                    loadResult = r;
                    // Not PostUi: without a handle it would run FinishLoad right here on this pool thread.
                    // Without a handle (or on failure) the 1 s UI timer picks the result up.
                    try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)FinishLoad); }
                    catch (Exception ex) { Log("FinishLoad post", ex); }
                    if (IsDisposed) loading = false;
                });
            }
            catch (Exception ex)
            {
                loading = false;
                Log("LoadProfiles", ex);
                SetMsg("Lỗi tải hồ sơ: " + ex.Message, true);
            }
        }

        // Background thread: touches the folder and the files only, never the UI or the fields the UI uses.
        private static LoadResult ReadProfiles(string configured, string userDir, string installDir)
        {
            var r = new LoadResult();
            var err = new StringBuilder();
            var choice = ProfileFolder.Resolve(configured, userDir, installDir, Directory.Exists);
            r.Folder = choice;
            if (choice.Missing)
            {
                err.AppendLine(choice.Custom
                    ? "Thư mục hồ sơ không tồn tại: " + choice.Folder
                    : "Chưa có hồ sơ máy bay. Đặt hồ sơ vào " + userDir);
            }
            else
            {
                try
                {
                    foreach (var d in Directory.GetDirectories(choice.Folder))
                    {
                        var pj = Path.Combine(d, "profile.json");
                        if (!File.Exists(pj)) continue;
                        try
                        {
                            var prof = Profile.Load(pj);
                            var skip = ProfileFolder.SkipReason(prof.Firmware, prof.RequireParams.Count);
                            if (skip != null) err.AppendLine(Path.GetFileName(d) + ": " + skip);
                            else r.List.Add(prof);
                        }
                        catch (Exception ex) { err.AppendLine(Path.GetFileName(d) + ": " + ex.Message); Log("Profile " + d, ex); }
                    }
                }
                catch (Exception ex) { err.AppendLine("Không đọc được thư mục hồ sơ: " + ex.Message); Log("Profile folder", ex); }
                if (r.List.Count == 0 && err.Length == 0)
                    err.AppendLine("Chưa có hồ sơ máy bay trong " + choice.Folder);
            }
            r.Errors = err.ToString().Trim();
            return r;
        }

        // UI thread only. Idempotent: BeginInvoke and the 1 s timer both call it, the first one takes the result.
        // (Loaded() runs on the UI thread: MainV2.cs:3733 Application.Idle -> PluginLoader.PluginInit; the timer is made there too.)
        private void FinishLoad()
        {
            var r = System.Threading.Interlocked.Exchange(ref loadResult, null);
            if (r == null) return;
            try
            {
                if (IsDisposed) return;
                string head = r.SaveError == null ? "" : r.SaveError + "\r\n";
                // The vehicle may have been armed during the read: keep the old profiles then.
                if (everLoaded && !(ProfileFolder.CanChange(FolderArmed(true), false)))
                {
                    SetMsg(head + "Chưa áp dụng thư mục hồ sơ vì máy bay đang ARM. Hồ sơ cũ được giữ. Lựa chọn mới đã lưu, sẽ có hiệu lực khi bấm Nạp lại (sau khi DISARM) hoặc mở lại ứng dụng.", true);
                    return;
                }
                everLoaded = true;
                folder = r.Folder;
                loadErrors = r.Errors;
                var list = r.List;

                // Swap the whole list, then forget everything tied to the old profiles.
                profiles = list;
                userOverride = false;
                chosen = false;
                last = null;
                cmbProfile.Items.Clear();
                foreach (var p in list) cmbProfile.Items.Add(p);
                if (list.Count > 0)
                {
                    cmbProfile.SelectedIndex = 0;
                    ApplyProfile(list[0]);
                }
                else
                {
                    cmbProfile.SelectedIndex = -1;
                    ApplyProfile(null);
                }
                if (loadErrors.Length > 0) SetMsg(head + loadErrors, true);
                else SetMsg(head + "Đã nạp " + list.Count + " hồ sơ từ " + folder.Folder + ".", r.SaveError != null);
            }
            catch (Exception ex)
            {
                Log("FinishLoad", ex);
                SetMsg("Lỗi tải hồ sơ: " + ex.Message, true);
            }
            finally
            {
                loading = false;
                if (!IsDisposed) UpdateFolderUi();
            }
        }

        private static string FolderSettingKey()
        {
            return ProfileFolder.SettingKey(Environment.MachineName);
        }

        // Last seen armed counts as armed (lost or stale link included). At click time, also ask the link directly.
        private bool FolderArmed(bool askLink)
        {
            if (armedLatch) return true;
            if (!askLink) return false;
            try
            {
                var com = MainV2.comPort;
                return com != null && com.BaseStream != null && com.BaseStream.IsOpen && com.MAV.cs.armed;
            }
            catch (Exception ex) { Log("FolderArmed", ex); return false; }
        }

        private void UpdateFolderUi()
        {
            lblFolder.Text = everLoaded
                ? "Thư mục hồ sơ: " + folder.Folder + (folder.Custom ? "" : " (mặc định)") + (folder.Missing ? " - KHÔNG TỒN TẠI" : "")
                : "Thư mục hồ sơ: đang xác định...";
            lblFolder.ForeColor = folder.Missing ? ColBad : ThemeManager.TextColor;
            bool can = !loading && ProfileFolder.CanChange(FolderArmed(false), false);
            btnFolder.Enabled = can;
            btnFolderDefault.Enabled = can && folder.Custom;
            btnFolderReload.Enabled = can;
            foreach (var b in new[] { btnFolder, btnFolderDefault, btnFolderReload })
            {
                b.BackColor = b.Enabled ? ColVtol : ColDisabled;
                b.ForeColor = Color.White;
            }
        }

        // Checked before and after the folder dialog: the vehicle may have been armed meanwhile.
        private bool FolderChangeOrRefuse()
        {
            if (loading)
            {
                SetMsg("Đang nạp hồ sơ, thử lại sau.", true);
                return false;
            }
            if (FolderArmed(true))
            {
                armedLatch = true;
                SetMsg("Từ chối đổi thư mục hồ sơ: lần cuối thấy máy bay đang ARM. Kết nối lại để xác nhận đã DISARM, hoặc mở lại ứng dụng.", true);
                UpdateFolderUi();
                return false;
            }
            return true;
        }

        private void SaveFolderAndReload(string value)
        {
            string saveError = null;
            try
            {
                Settings.Instance[FolderSettingKey()] = value;
                Settings.Instance.Save();
            }
            catch (Exception ex)
            {
                Log("save folder", ex);
                saveError = "Không lưu được cấu hình (" + ex.Message + "): lần mở sau sẽ về thư mục cũ.";
            }
            BeginLoad(saveError);
        }

        private void OnChooseFolder()
        {
            if (!FolderChangeOrRefuse()) return;
            string picked;
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Chọn thư mục chứa hồ sơ máy bay (mỗi máy bay một thư mục con có profile.json)";
                if (!folder.Missing && folder.Folder.Length > 0) dlg.SelectedPath = folder.Folder;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                picked = dlg.SelectedPath;
            }
            if (!FolderChangeOrRefuse()) return;
            SaveFolderAndReload(picked);
        }

        private void OnFolderDefault()
        {
            if (!FolderChangeOrRefuse()) return;
            SaveFolderAndReload("");
        }

        private void OnFolderReload()
        {
            if (!FolderChangeOrRefuse()) return;
            BeginLoad(null);
        }

        private void ApplyProfile(Profile p)
        {
            current = p;
            checkPanel.Controls.Clear();
            itemControls.Clear();
            if (p == null)
            {
                lblProfileInfo.Text = "";
                RefreshChecklist();
                return;
            }

            lblProfileInfo.Text = p.Description + (string.IsNullOrEmpty(p.StatusText) ? "" : "\r\n" + p.StatusText);
            lblProfileInfo.ForeColor = p.IsDraft ? ColBad : lblConn.ForeColor;

            foreach (var it in p.Items)
            {
                Control c;
                if (it.IsAuto)
                {
                    c = Lbl(it.Text, 10, false);
                }
                else
                {
                    var cb = new CheckBox();
                    cb.Text = it.Text;
                    cb.AutoSize = true;
                    cb.MaximumSize = new Size(550, 0);
                    cb.Font = new Font("Segoe UI", 10);
                    cb.Margin = new Padding(4, 2, 4, 2);
                    cb.CheckedChanged += H("manualChecked", RefreshChecklist);
                    c = cb;
                }
                c.Tag = it;
                itemControls[it] = c;
                checkPanel.Controls.Add(c);
            }
            ThemeManager.ApplyThemeTo(checkPanel);
            ResetManual();
        }

        private void ResetManual()
        {
            foreach (var kv in itemControls)
            {
                var cb = kv.Value as CheckBox;
                if (cb != null) cb.Checked = false;
            }
            RefreshChecklist();
        }

        // ---------- Loop (thread nen)

        public void LoopTick()
        {
            var prof = current;
            Snapshot s;
            try { s = BuildSnapshot(prof); }
            catch (Exception ex)
            {
                Log("BuildSnapshot", ex);
                s = EmptySnapshot(prof);
            }
            PostUi(() => UpdateUi(s));
        }

        // Snapshot "khong ket noi" dung khi doc du lieu bi loi: moi thu deu that bai.
        private Snapshot EmptySnapshot(Profile prof)
        {
            var s = new Snapshot();
            s.Tick = Environment.TickCount;
            s.Profile = prof;
            if (prof != null)
            {
                s.AutoOk = new bool[prof.Items.Count];
                s.AutoDetail = new string[prof.Items.Count];
                for (int i = 0; i < s.AutoDetail.Length; i++) s.AutoDetail[i] = "lỗi đọc dữ liệu";
            }
            return s;
        }

        private static string ResolveName(string name, Func<string, bool> has)
        {
            if (has(name)) return name;
            string alt;
            if (Alias.TryGetValue(name, out alt) && has(alt)) return alt;
            return null;
        }

        private static bool Same(double a, double b)
        {
            return Math.Abs(a - b) <= 1e-4 * Math.Max(1, Math.Abs(a));
        }

        private bool MatchesProfile(Profile p, string fw, int paramCount, Func<string, bool> has, Func<string, double> get)
        {
            if (p == null) return false;
            if (!string.Equals(p.Firmware, fw, StringComparison.OrdinalIgnoreCase)) return false;
            if (p.RequireParams.Count > 0 && paramCount == 0) return false;
            foreach (var kv in p.RequireParams)
            {
                var n = ResolveName(kv.Key, has);
                if (n == null || !Same(kv.Value, get(n))) return false;
            }
            return true;
        }

        // Theo doi vong doi ket noi "song" (mo cong + du lieu moi): dang ky VIBRATION.
        private void HandleLink(MAVLinkInterface com, bool live)
        {
            lock (subLock)
            {
                if (down) return;
                if (live == wasLive) return;
                wasLive = live;
                UnsubVibe();
                if (!live || com == null) return;
                var mav = com.MAV;
                var sys = (byte)mav.sysid; var comp = (byte)mav.compid;
                try
                {
                    vibeCom = com;
                    vibeSub = com.SubscribeToPacketType(MAVLink.MAVLINK_MSG_ID.VIBRATION, m =>
                    {
                        vibeTick = Environment.TickCount;
                        vibeSeen = true;
                        return true;
                    }, sys, comp);
                }
                catch (Exception ex) { Log("subscribe VIBRATION", ex); }
            }
        }

        private volatile bool down;   // da Shutdown: khong dang ky lai

        private void UnsubVibe()
        {
            try
            {
                if (vibeSub != 0 && vibeCom != null) vibeCom.UnSubscribeToPacketType(vibeSub);
            }
            catch (Exception ex) { Log("unsubscribe VIBRATION", ex); }
            vibeSub = 0;
            vibeCom = null;
            vibeSeen = false;
        }

        public void Shutdown()
        {
            try
            {
                lock (subLock) { down = true; wasLive = false; UnsubVibe(); }
                if (staleTimer != null) staleTimer.Stop();
            }
            catch (Exception ex) { Log("Shutdown", ex); }
        }

        private Snapshot BuildSnapshot(Profile prof)
        {
            var s = new Snapshot();
            s.Tick = Environment.TickCount;
            s.Profile = prof;
            var com = MainV2.comPort;
            s.Connected = com != null && com.BaseStream != null && com.BaseStream.IsOpen;

            Func<string, bool> has = n => false;
            Func<string, double> get = n => double.NaN;

            if (s.Connected)
            {
                var mav = com.MAV;
                var cs = mav.cs;
                s.Fresh = (DateTime.UtcNow - mav.lastvalidpacket).TotalSeconds < 2;
                s.SysId = (byte)mav.sysid;
                s.Firmware = cs.firmware.ToString();
                s.Armed = cs.armed;
                double mult = CurrentState.multiplierspeed == 0 ? 1 : CurrentState.multiplierspeed;
                s.Airspeed = cs.airspeed / mult;
                s.GpsFix = cs.gpsstatus;
                s.Sats = cs.satcount;
                s.Hdop = cs.gpshdop;
                s.BattV = cs.battery_voltage;
                s.EkfStatus = cs.ekfstatus;
                s.EkfSeen = cs.ekfflags != 0;
                s.VibeMax = Math.Max(Math.Abs(cs.vibex), Math.Max(Math.Abs(cs.vibey), Math.Abs(cs.vibez)));
                // prearm: phai da nhan SYS_STATUS, bit PREARM_CHECK duoc bat va dang khoe (chua nhan = that bai)
                s.PrearmSeen = cs.sensors_enabled.seen && cs.sensors_health.seen;
                s.PrearmOk = s.PrearmSeen && cs.sensors_enabled.prearm && cs.sensors_health.prearm;

                HandleLink(com, s.Live);
                s.VibeSeen = vibeSeen && (Environment.TickCount - vibeTick) < 5000;

                var pl = mav.param;
                s.ParamCount = pl.Count;
                has = n => pl.ContainsKey(n);
                get = n =>
                {
                    var q = pl[n];
                    return q == null ? double.NaN : q.Value;
                };

                // cam bien airspeed: ARSPD_TYPE / ARSPD1_TYPE / AIRSPEED_TYPE (cai dau tien ton tai) != 0
                foreach (var n in new[] { "ARSPD_TYPE", "ARSPD1_TYPE", "AIRSPEED_TYPE" })
                {
                    if (has(n)) { s.HasAirspeed = get(n) != 0; break; }
                }
            }
            else
            {
                HandleLink(com, false);
            }

            // tu chon ho so
            var list = profiles;   // read once: a reload swaps the whole list
            for (int i = 0; i < list.Count; i++)
            {
                if (s.Live && s.ParamCount > 0 && MatchesProfile(list[i], s.Firmware, s.ParamCount, has, get))
                {
                    s.AutoProfile = list[i];
                    break;
                }
            }

            if (prof == null) return s;

            s.ProfileMatch = s.Live && s.ParamCount > 0 && MatchesProfile(prof, s.Firmware, s.ParamCount, has, get);

            // checklist tu dong
            s.AutoOk = new bool[prof.Items.Count];
            s.AutoDetail = new string[prof.Items.Count];
            for (int i = 0; i < prof.Items.Count; i++)
            {
                var it = prof.Items[i];
                if (!it.IsAuto) continue;
                string d;
                s.AutoOk[i] = Eval(it.Check, s, prof, out d);
                s.AutoDetail[i] = d;
            }
            // dieu kien cung, danh gia trong code ke ca khi checklist JSON bo sot
            s.HardOk = HardChecksOk(s, prof);
            return s;
        }

        internal static bool HardChecksOk(Snapshot s, Profile p)
        {
            string d;
            return Eval("prearm", s, p, out d) && Eval("gps", s, p, out d) && Eval("ekf", s, p, out d) && Eval("profileMatch", s, p, out d);
        }

        // Danh gia mot check tu dong. "Chua biet" luon tinh la that bai.
        private static bool Eval(string check, Snapshot s, Profile prof, out string d)
        {
            d = "";
            bool ok;
            switch (check)
            {
                case "connected":
                    ok = s.Live; if (!ok) d = s.Connected ? "MẤT TÍN HIỆU" : "chưa kết nối"; break;
                case "profileMatch":
                    ok = s.ProfileMatch; if (!ok) d = "firmware/tham số không khớp hồ sơ (" + s.Firmware + ")"; break;
                case "gps":
                    ok = s.Live && s.GpsFix >= 3 && s.Sats >= prof.MinSats && s.Hdop <= prof.MaxHdop;
                    if (!ok) d = string.Format(CultureInfo.InvariantCulture, "fix {0:0}, sats {1:0}, hdop {2:0.0}", s.GpsFix, s.Sats, s.Hdop);
                    break;
                case "ekf":
                    ok = s.Live && s.EkfSeen && s.EkfStatus < 0.5;
                    if (!ok) d = s.EkfSeen ? string.Format(CultureInfo.InvariantCulture, "ekf {0:0.00}", s.EkfStatus) : "chưa có EKF";
                    break;
                case "battery":
                    ok = s.Live && prof.CellCount > 0 && s.BattV / prof.CellCount > prof.CellWarnV;
                    if (!ok) d = string.Format(CultureInfo.InvariantCulture, "{0:0.0} V ({1:0.00} V/cell)", s.BattV, prof.CellCount > 0 ? s.BattV / prof.CellCount : 0);
                    break;
                case "airspeedStill":
                    ok = s.Live && s.HasAirspeed && !s.Armed && Math.Abs(s.Airspeed) < 3;
                    if (!ok) d = !s.HasAirspeed ? "không có cảm biến airspeed" : (s.Armed ? "đang ARM" : string.Format(CultureInfo.InvariantCulture, "{0:0.0} m/s", s.Airspeed));
                    break;
                case "vibe":
                    ok = s.Live && s.VibeSeen && s.VibeMax < prof.MaxVibe;
                    if (!ok) d = s.VibeSeen ? string.Format(CultureInfo.InvariantCulture, "{0:0.0}", s.VibeMax) : "chưa nhận VIBRATION";
                    break;
                case "prearm":
                    ok = s.Live && s.PrearmOk;
                    if (!ok) d = s.PrearmSeen ? "PreArm chưa đạt" : "chưa nhận SYS_STATUS";
                    break;
                default:
                    ok = false; d = "chưa hỗ trợ";
                    break;
            }
            return ok;
        }

        // ---------- cap nhat UI (thread UI)

        // snapshot cuoi cung duoc ap dung khong qua 3 s
        private bool UiFresh
        {
            get { return lastApplyTick != 0 && Environment.TickCount - lastApplyTick < 3000; }
        }

        private bool AllManualTicked()
        {
            var p = current;
            if (p == null) return false;
            foreach (var it in p.Items)
            {
                if (it.IsAuto) continue;
                Control c;
                var cb = itemControls.TryGetValue(it, out c) ? c as CheckBox : null;
                if (cb == null || !cb.Checked) return false;   // a manual item without its checkbox counts as not ticked
            }
            return true;
        }

        // Checklist dat: dieu kien cung dat, moi muc tu dong dat, moi o tay da tick (chi de hien thi, khong chan hanh dong nao).
        // Freshness is measured from when the snapshot was built (s.Tick), not from when the UI applied it.
        // A snapshot from the future (negative age) is not fresh either.
        internal static bool ChecklistPass(Snapshot s, Profile current, bool allManualTicked, int nowTick)
        {
            var p = current;
            if (s == null || p == null || !ReferenceEquals(s.Profile, p)) return false;
            int age = unchecked(nowTick - s.Tick);
            if (!s.Connected || !s.Fresh || age < 0 || age > 3000) return false;
            if (p.Items.Count == 0 || !s.HardOk) return false;
            for (int i = 0; i < p.Items.Count; i++)
            {
                if (p.Items[i].IsAuto && (i >= s.AutoOk.Length || !s.AutoOk[i])) return false;
            }
            return allManualTicked;
        }

        // UI thread. Single place that writes the summary label.
        private void RefreshChecklist()
        {
            if (lblChecklist == null || lblChecklist.IsDisposed) return;
            bool pass = ChecklistPass(last, current, AllManualTicked(), Environment.TickCount);
            lblChecklist.Text = pass ? "Checklist: ĐẠT" : "Checklist: CHƯA ĐẠT";
            lblChecklist.ForeColor = pass ? ColOk : ColBad;
        }

        private void ApplyGating(Snapshot s)
        {
            bool ui = UiFresh;
            UpdateFolderUi();
            if (s != null && (!ui || (s.Connected && !s.Fresh)))
            {
                lblConn.Text = "MẤT TÍN HIỆU / dữ liệu cũ";
                lblConn.ForeColor = ColBad;
            }
        }

        private void UpdateUi(Snapshot s)
        {
            try
            {
                if (IsDisposed) return;
                last = s;
                lastApplyTick = Environment.TickCount == 0 ? 1 : Environment.TickCount;
                armedLatch = ProfileFolder.ArmedLatch(armedLatch, s.Live, s.Armed);   // before any early return below

                // mat ket noi -> reset
                if (lastConnected && !s.Live)
                {
                    ResetManual();
                    userOverride = false;
                    chosen = false;
                }
                lastConnected = s.Live;

                // ARMED -> DISARMED: bat tick lai tu dau
                if (lastArmed && !s.Armed) ResetManual();
                lastArmed = s.Armed;

                // tu chon ho so
                if (!userOverride)
                {
                    var auto = s.AutoProfile;
                    int autoIndex = auto == null ? -1 : profiles.IndexOf(auto);
                    if (autoIndex >= 0)
                    {
                        chosen = true;
                        if (!ReferenceEquals(auto, current))
                        {
                            cmbProfile.SelectedIndex = autoIndex;
                            ApplyProfile(auto);
                            return; // snapshot tiep theo se dung ho so moi
                        }
                    }
                    else if (auto == null)
                    {
                        chosen = false;   // (a match left over from before a reload is ignored, not treated as "no match")
                    }
                }
                if (!ReferenceEquals(s.Profile, current))
                {
                    RefreshChecklist();   // last = s was set above: a snapshot of another profile must not leave "ĐẠT" on screen
                    return;
                }

                var p = current;
                lblConn.Text = s.Connected
                    ? "Đã kết nối - sysid " + s.SysId + " - " + s.Firmware + (p != null ? " - hồ sơ: " + p.Name : "") + (chosen ? "" : " (chưa khớp hồ sơ)")
                    : "Chưa kết nối";
                lblConn.ForeColor = s.Connected ? ColOk : ColBad;

                // checklist
                if (p != null)
                {
                    for (int i = 0; i < p.Items.Count; i++)
                    {
                        var it = p.Items[i];
                        Control c;
                        if (!itemControls.TryGetValue(it, out c)) continue;
                        if (it.IsAuto)
                        {
                            bool ok = i < s.AutoOk.Length && s.AutoOk[i];
                            string det = i < s.AutoDetail.Length ? s.AutoDetail[i] : null;
                            c.Text = (ok ? "✔ " : "✖ ") + it.Text + (!ok && !string.IsNullOrEmpty(det) ? "  [" + det + "]" : "");
                            c.ForeColor = ok ? ColOk : ColBad;
                        }
                        else
                        {
                            var cb = (CheckBox)c;
                            c.Text = (cb.Checked ? "✔ " : "✖ ") + it.Text;
                            c.ForeColor = cb.Checked ? ColOk : ColBad;
                        }
                    }
                }
                RefreshChecklist();
                ApplyGating(s);
            }
            catch (Exception ex)
            {
                Log("UpdateUi", ex);
                try { RefreshChecklist(); } catch (Exception ex2) { Log("UpdateUi/RefreshChecklist", ex2); }
            }
        }
    }
}
#endif
