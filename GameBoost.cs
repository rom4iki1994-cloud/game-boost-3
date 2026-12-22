using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using WF = System.Windows.Forms;
using Shapes = System.Windows.Shapes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

namespace GameBoost {
public class Row {
  public int Pid { get; set; }
  public string Name { get; set; }
  public double Cpu { get; set; }
  public double MemoryMb { get; set; }
  public double ReadMb { get; set; }
  public double WriteMb { get; set; }
  public string Risk { get; set; }
}
class Snap { public TimeSpan Cpu; public DateTime Time; public ulong Read, Write; }

static class Native {
  [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
  [StructLayout(LayoutKind.Sequential)] public struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, Read, Write, Other; }
  [StructLayout(LayoutKind.Sequential)] public struct MemStatus { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirt, AvailVirt, Ext; }
  [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
  [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll")] public static extern bool GetProcessIoCounters(IntPtr h, out IoCounters c);
  [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MemStatus m);
  [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}

class App {
  readonly Dictionary<int, Snap> last = new Dictionary<int, Snap>();
  readonly List<Row> rows = new List<Row>();
  readonly List<string> events = new List<string>();
  Window win; DataGrid grid; long idle0, total0; bool busy;

  T Get<T>(string name) { return (T)win.FindName(name); }
  void Status(string s) { Get<TextBlock>("StatusText").Text = s; }

  [STAThread] static void Main() { new App().Run(); }

  void Run() {
    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml"))
      win = (Window)XamlReader.Load(s);
    grid = Get<DataGrid>("ProcessesGrid");
    grid.ItemsSource = rows;
    grid.Items.SortDescriptions.Add(new SortDescription("Cpu", ListSortDirection.Descending));
    Get<TextBox>("Search").TextChanged += (o, e) => {
      var q = Get<TextBox>("Search").Text.Trim();
      grid.Items.Filter = x => ((Row)x).Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
    };
    Get<Button>("ScanButton").Click += async (o, e) => await Scan();
    Get<Button>("ExportButton").Click += (o, e) => Export();
    Get<Button>("TaskButton").Click += (o, e) => Open("taskmgr.exe", "");
    Get<Button>("RelButton").Click += (o, e) => Open("perfmon.exe", "/rel");
    Get<Button>("RelButton2").Click += (o, e) => Open("perfmon.exe", "/rel");
    Get<Button>("GameModeButton").Click += (o, e) => Open("ms-settings:gaming-gamemode", "");
    win.SourceInitialized += (o, e) => { int dark = 1; Native.DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(win).Handle, 20, ref dark, 4); };
    SetupTray();
    Get<Button>("GameOn").Click += (o, e) => Profile(true);
    Get<Button>("GameOff").Click += (o, e) => Profile(false);
    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    timer.Tick += async (o, e) => await Refresh();
    win.Loaded += async (o, e) => { timer.Start(); await Refresh(); };
    new Application().Run(win);
  }

  readonly Queue<double> cpuHist = new Queue<double>(), ramHist = new Queue<double>();
  WF.NotifyIcon tray; double cpuNow, ramNow; int highCount; DateTime warned;
  const string HighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

  void SetupTray() {
    tray = new WF.NotifyIcon { Icon = System.Drawing.SystemIcons.Application, Text = "GameBoost", Visible = true };
    Action show = () => { win.Show(); win.WindowState = WindowState.Normal; win.Activate(); };
    var menu = new WF.ContextMenu();
    menu.MenuItems.Add("Открыть", (o, e) => show());
    menu.MenuItems.Add("Выход", (o, e) => win.Close());
    tray.ContextMenu = menu;
    tray.DoubleClick += (o, e) => show();
    win.StateChanged += (o, e) => { if (win.WindowState == WindowState.Minimized) win.Hide(); };
    win.Closed += (o, e) => tray.Dispose();
  }

  void Track() {
    Plot("CpuLine", cpuHist, cpuNow);
    Plot("RamLine", ramHist, ramNow);
    highCount = cpuNow > 90 ? highCount + 1 : 0;
    if (highCount >= 5 && (DateTime.Now - warned).TotalMinutes >= 5) {
      warned = DateTime.Now;
      tray.ShowBalloonTip(5000, "GameBoost", "Загрузка CPU выше 90% уже около 10 секунд.", WF.ToolTipIcon.Warning);
    }
  }

  void Plot(string name, Queue<double> hist, double value) {
    hist.Enqueue(value);
    if (hist.Count > 60) hist.Dequeue();
    Get<Shapes.Polyline>(name).Points = new PointCollection(hist.Select((v, i) => new Point(i * 4, 60 - v * 0.6)));
  }

  static string PowerCfg(string args) {
    var info = new ProcessStartInfo("powercfg.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
    using (var p = Process.Start(info)) {
      var text = p.StandardOutput.ReadToEnd();
      p.WaitForExit();
      if (p.ExitCode != 0) throw new Exception("эта схема питания недоступна на данном компьютере.");
      return text;
    }
  }

  void Profile(bool game) {
    try {
      var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameBoost");
      var file = Path.Combine(dir, "previous-power.txt");
      if (game) {
        var current = Regex.Match(PowerCfg("/getactivescheme"), "[0-9a-fA-F-]{36}").Value;
        if (current != HighPerf) { Directory.CreateDirectory(dir); File.WriteAllText(file, current); }
        PowerCfg("/setactive " + HighPerf);
        Status("Включена высокая производительность.");
      } else {
        if (!File.Exists(file)) { Status("Прежняя схема не сохранена."); return; }
        PowerCfg("/setactive " + File.ReadAllText(file).Trim());
        Status("Прежняя схема питания восстановлена.");
      }
    } catch (Exception ex) { Status("Не удалось переключить питание: " + ex.Message); }
  }

  List<Row> Sample() {
    var list = new List<Row>();
    foreach (var p in Process.GetProcesses()) {
      using (p) {
        if (p.Id == 0) continue; // Idle is not a load
        try {
          var row = new Row { Pid = p.Id, Name = p.ProcessName, MemoryMb = Math.Round(p.WorkingSet64 / 1048576d, 1) };
          var now = new Snap { Time = DateTime.UtcNow };
          bool cpuOk = true;
          try { now.Cpu = p.TotalProcessorTime; } catch { cpuOk = false; } // protected process: keep the row
          var h = Native.OpenProcess(0x1000, false, p.Id);
          if (h != IntPtr.Zero) {
            Native.IoCounters c;
            if (Native.GetProcessIoCounters(h, out c)) { now.Read = c.Read; now.Write = c.Write; }
            Native.CloseHandle(h);
          }
          Snap old;
          if (last.TryGetValue(p.Id, out old)) {
            double sec = (now.Time - old.Time).TotalSeconds;
            if (cpuOk && sec > 0) row.Cpu = Math.Round(Math.Max(0, Math.Min(100, (now.Cpu - old.Cpu).TotalSeconds / sec / Environment.ProcessorCount * 100)), 1);
            if (now.Read >= old.Read && sec > 0) row.ReadMb = Math.Round((now.Read - old.Read) / 1048576d / sec, 2);
            if (now.Write >= old.Write && sec > 0) row.WriteMb = Math.Round((now.Write - old.Write) / 1048576d / sec, 2);
          }
          last[p.Id] = now;
          row.Risk = row.Cpu > 25 ? "Высокая нагрузка" : row.MemoryMb > 1200 ? "Много RAM" : "Норма";
          list.Add(row);
        } catch (InvalidOperationException) { } // process exited
      }
    }
    var alive = new HashSet<int>(list.Select(r => r.Pid));
    foreach (var id in last.Keys.Where(k => !alive.Contains(k)).ToArray()) last.Remove(id);
    return list;
  }

  async Task Refresh() {
    if (busy) return;
    busy = true;
    try {
      var fresh = (await Task.Run(() => Sample())).ToDictionary(r => r.Pid);
      // update rows in place so sorting, selection and scroll survive
      rows.RemoveAll(r => !fresh.ContainsKey(r.Pid));
      foreach (var r in rows) {
        var n = fresh[r.Pid];
        r.Name = n.Name; r.Cpu = n.Cpu; r.MemoryMb = n.MemoryMb; r.ReadMb = n.ReadMb; r.WriteMb = n.WriteMb; r.Risk = n.Risk;
        fresh.Remove(r.Pid);
      }
      rows.AddRange(fresh.Values);
      grid.Items.Refresh();
      long idle, kernel, user;
      if (Native.GetSystemTimes(out idle, out kernel, out user)) {
        long total = kernel + user;
        if (total0 > 0 && total > total0) {
          cpuNow = 100.0 * (1 - (double)(idle - idle0) / (total - total0));
          Get<TextBlock>("CpuTop").Text = cpuNow.ToString("0") + "%";
        }
        idle0 = idle; total0 = total;
      }
      var m = new Native.MemStatus { Length = (uint)Marshal.SizeOf(typeof(Native.MemStatus)) };
      if (Native.GlobalMemoryStatusEx(ref m)) {
        ramNow = m.Load;
        Get<TextBlock>("RamText").Text = string.Format("{0}% ({1:0.0}/{2:0.0} GB)", m.Load, (m.Total - m.Avail) / 1073741824d, m.Total / 1073741824d);
      }
      Track();
      Get<TextBlock>("ProcCount").Text = rows.Count.ToString();
    } catch (Exception ex) { Status("Ошибка мониторинга: " + ex.Message); }
    finally { busy = false; }
  }

  static List<string> ReadLog(string log) {
    var result = new List<string>();
    var query = new EventLogQuery(log, PathType.LogName, "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]") { ReverseDirection = true };
    try {
      using (var reader = new EventLogReader(query)) {
        EventRecord ev;
        while (result.Count < 80 && (ev = reader.ReadEvent()) != null) {
          using (ev) {
            string msg = null;
            try { msg = ev.FormatDescription(); } catch { }
            if (msg == null) msg = string.Join(" ", ev.Properties.Select(x => Convert.ToString(x.Value)));
            msg = msg.Replace("\r", " ").Replace("\n", " ");
            if (msg.Length > 300) msg = msg.Substring(0, 300) + "…";
            result.Add(string.Format("{0:dd.MM HH:mm:ss} | {1} | {2} | ID {3} | {4} | {5}", ev.TimeCreated, log, ev.ProviderName, ev.Id, ev.Level == 1 ? "Критическая" : "Ошибка", msg));
          }
        }
      }
    } catch (Exception ex) { result.Add("Не удалось прочитать журнал " + log + ": " + ex.Message); }
    return result;
  }

  async Task Scan() {
    var button = Get<Button>("ScanButton");
    button.IsEnabled = false; Status("Сканирование журналов Windows…");
    var found = await Task.Run(() => ReadLog("Application").Concat(ReadLog("System")).ToList());
    events.Clear(); events.AddRange(found);
    if (events.Count == 0) events.Add("Ошибок за последние 24 часа не найдено.");
    Get<ListBox>("EventsList").ItemsSource = events.ToList();
    Status("Найдено записей: " + found.Count + ". Не каждая из них означает проблему.");
    button.IsEnabled = true;
  }

  void Export() {
    try {
      var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "GameBoost_Report_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");
      var b = new StringBuilder("GAMEBOOST REPORT " + DateTime.Now + "\r\n\r\nPROCESSES:\r\n");
      foreach (var p in rows.OrderByDescending(r => r.Cpu))
        b.AppendFormat("{0} (PID {1}) CPU {2}% RAM {3} MB Read {4} Write {5} MB/s\r\n", p.Name, p.Pid, p.Cpu, p.MemoryMb, p.ReadMb, p.WriteMb);
      b.Append("\r\nEVENTS:\r\n" + string.Join("\r\n", events));
      File.WriteAllText(path, b.ToString(), Encoding.UTF8);
      Status("Отчёт сохранён: " + path);
    } catch (Exception ex) { Status("Не удалось сохранить отчёт: " + ex.Message); }
  }

  void Open(string file, string args) {
    try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }
    catch (Exception ex) { Status(ex.Message); }
  }
}
}
