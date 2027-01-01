<#
  VoiceType для Windows — диктовка голосом в активное поле ввода.
  Живёт в трее, слушает глобальную горячую клавишу: нажал — пишет, нажал ещё раз —
  отправляет на сервер и вставляет распознанный текст туда, где стоит курсор.

  Запускать через VoiceType.cmd (Windows PowerShell 5.1, STA — нужен для буфера обмена).
#>

# ------------------------------------------------------------------ конфиг
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Net.Http

$here      = Split-Path -Parent $MyInvocation.MyCommand.Path
$appData   = Join-Path $env:APPDATA 'VoiceType'
$cfgLocal  = Join-Path $here 'config.json'
$cfgRoam   = Join-Path $appData 'config.json'
$cfgPath   = if (Test-Path $cfgLocal) { $cfgLocal } else { $cfgRoam }

if (-not (Test-Path $cfgPath)) {
    New-Item -ItemType Directory -Force -Path $appData | Out-Null
    @{ server = 'http://127.0.0.1:8787'; token = ''; mode = 'clean'; lang = 'ru'
       trigger = @{ type = 'double'; key = 'Ctrl'; doubleTapMs = 350
                    holdMinMs = 200; swallowKey = $true }
       restoreClipboard = $true } |
        ConvertTo-Json -Depth 4 | Set-Content -Path $cfgRoam -Encoding UTF8
    $cfgPath = $cfgRoam
}
$cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json

# Старые конфиги знают только hotkey = 'Ctrl+Alt+Space' — читаем их как режим combo.
function Prop($o, $name, $default) {
    if ($o -and $o.PSObject.Properties[$name] -and $null -ne $o.$name) { $o.$name } else { $default }
}
$trg = Prop $cfg 'trigger' $null
if (-not $trg) {
    $trg = [pscustomobject]@{ type = 'combo'; key = (Prop $cfg 'hotkey' 'Ctrl+Alt+Space') }
}
$trgType   = ([string](Prop $trg 'type' 'combo')).ToLower()
$trgKey    = [string](Prop $trg 'key' 'Ctrl+Alt+Space')
$trgDouble = [int](Prop $trg 'doubleTapMs' 350)
$trgHold   = [int](Prop $trg 'holdMinMs' 200)
$trgSwallow= [bool](Prop $trg 'swallowKey' $true)
# Текст всегда кладём в буфер: если автовставка не попала в поле, выручает Ctrl+V.
$script:autoPaste = [bool](Prop $cfg 'autoPaste' $true)
$script:keepClip  = -not [bool](Prop $cfg 'restoreClipboard' $false)

# ------------------------------------------------------------------ WinAPI
Add-Type -ReferencedAssemblies System.Windows.Forms -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VT {
  public class HotKey : NativeWindow, IDisposable {
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    const int WM_HOTKEY = 0x0312;
    public event EventHandler Pressed;
    public HotKey(uint mod, uint vk) {
      CreateHandle(new CreateParams());
      if (!RegisterHotKey(this.Handle, 1, mod, vk))
        throw new Exception("Горячая клавиша занята другой программой");
    }
    protected override void WndProc(ref Message m) {
      if (m.Msg == WM_HOTKEY && Pressed != null) Pressed(this, EventArgs.Empty);
      base.WndProc(ref m);
    }
    public void Dispose() { UnregisterHotKey(this.Handle, 1); DestroyHandle(); }
  }

  /*
    Двойное нажатие и удержание ловятся только низкоуровневым хуком: RegisterHotKey
    не умеет отслеживать одиночные модификаторы вроде Ctrl. Хук живёт на своём потоке
    со своим циклом сообщений — иначе Windows снимает его, пока скрипт ждёт сервер.
  */
  public static class Trig {
    public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc cb, IntPtr mod, uint tid);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string n);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    const int LLKHF_INJECTED = 0x10;

    static IntPtr hook = IntPtr.Zero;
    static HookProc proc;                 // держим ссылку: иначе сборщик мусора съест делегат
    static int[] keys = new int[0];       // коды целевой клавиши (Ctrl = левый и правый)
    static int[] mods = new int[0];       // что должно быть зажато вместе с ней
    static int mode;                      // 1 = двойное нажатие, 2 = удержание
    static int doubleMs, holdMs;
    static bool swallow, isDown;
    static int lastTap, heldFrom;

    static readonly System.Collections.Concurrent.ConcurrentQueue<string> events =
        new System.Collections.Concurrent.ConcurrentQueue<string>();

    /** Следующее событие или null. Скрипт разбирает очередь таймером. */
    public static string Next() { string s; return events.TryDequeue(out s) ? s : null; }

    public static void Start(int m, int[] k, int[] md, int dbl, int hold, bool swal) {
      mode = m; keys = k; mods = md; doubleMs = dbl; holdMs = hold; swallow = swal;
      var t = new System.Threading.Thread(delegate() {
        proc = new HookProc(Cb);
        hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
        Application.Run();
      });
      t.IsBackground = true;
      t.SetApartmentState(System.Threading.ApartmentState.STA);
      t.Start();
    }

    static bool Match(int vk) { foreach (int k in keys) if (k == vk) return true; return false; }
    static bool ModsHeld() {
      foreach (int m in mods) if ((GetAsyncKeyState(m) & 0x8000) == 0) return false;
      return true;
    }

    static IntPtr Cb(int code, IntPtr w, IntPtr l) {
      if (code >= 0) {
        int vk = Marshal.ReadInt32(l);
        int flags = Marshal.ReadInt32(l, 8);
        // Свои же нажатия (вставка через Ctrl+V) в расчёт не берём.
        if ((flags & LLKHF_INJECTED) == 0 && Match(vk)) {
          int msg = (int)w;
          bool down = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
          bool up = (msg == WM_KEYUP || msg == WM_SYSKEYUP);
          if (mode == 1) {
            if (down && !isDown) {
              isDown = true;
              if (ModsHeld()) {
                int now = Environment.TickCount;
                if (lastTap != 0 && now - lastTap <= doubleMs) { events.Enqueue("TOGGLE"); lastTap = 0; }
                else lastTap = now;
              }
            } else if (up) isDown = false;
          } else if (mode == 2) {
            if (down && !isDown) { isDown = true; heldFrom = Environment.TickCount; events.Enqueue("DOWN"); }
            else if (up && isDown) {
              isDown = false;
              events.Enqueue(Environment.TickCount - heldFrom >= holdMs ? "UP" : "CANCEL");
            }
            if (swallow) return (IntPtr)1;
          }
        }
      }
      return CallNextHookEx(hook, code, w, l);
    }
  }

  public static class Win {
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern int mciSendStringW(string cmd, StringBuilder ret, int len, IntPtr h);
    public static string Mci(string cmd) {
      var sb = new StringBuilder(512);
      int r = mciSendStringW(cmd, sb, 511, IntPtr.Zero);
      return r == 0 ? sb.ToString() : "MCI_ERR_" + r;
    }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    public static string ForegroundApp() {
      try {
        int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        return System.Diagnostics.Process.GetProcessById(pid).ProcessName;
      } catch { return ""; }
    }
  }
}
"@

# ------------------------------------------------------------------ трей
function New-DotIcon([System.Drawing.Color]$color) {
    $bmp = [System.Drawing.Bitmap]::new(16, 16)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.FillEllipse([System.Drawing.SolidBrush]::new($color), 1, 1, 14, 14)
    $g.Dispose()
    [System.Drawing.Icon]::FromHandle($bmp.GetHicon())
}
$icons = @{
    idle = New-DotIcon ([System.Drawing.Color]::FromArgb(70, 130, 220))
    rec  = New-DotIcon ([System.Drawing.Color]::FromArgb(220, 60, 60))
    busy = New-DotIcon ([System.Drawing.Color]::FromArgb(230, 160, 40))
}

# Человеческое описание триггера — для подсказки в трее и уведомлений.
$trgLabel = switch ($trgType) {
    'double' { "двойное нажатие $trgKey" }
    'hold'   { "удержание $trgKey" }
    default  { $trgKey }
}

$tray = [System.Windows.Forms.NotifyIcon]::new()
$tray.Icon = $icons.idle
$tray.Visible = $true
$tray.Text = "VoiceType — $trgLabel"

$menu = [System.Windows.Forms.ContextMenuStrip]::new()
$miInfo = $menu.Items.Add("Запуск: $trgLabel")
$miInfo.Enabled = $false
$miCfg = $menu.Items.Add('Настройки…')
$miCfg.add_Click({ Show-Settings })
$miFile = $menu.Items.Add('Открыть config.json')
$miFile.add_Click({ Start-Process notepad.exe $cfgPath })
$miExit = $menu.Items.Add('Выход')
$miExit.add_Click({
    if ($script:hk) { $script:hk.Dispose() }
    $tray.Visible = $false
    [System.Windows.Forms.Application]::ExitThread()
})
$tray.ContextMenuStrip = $menu

function Notify($title, $text, $icon = 'Info') {
    $tray.ShowBalloonTip(2500, $title, $text, $icon)
}
function Set-State($s) {
    $script:state = $s
    $tray.Icon = $icons[$s]
    $tray.Text = switch ($s) {
        'idle' { "VoiceType — $trgLabel" }
        'rec'  { 'VoiceType — идёт запись…' }
        'busy' { 'VoiceType — распознаю…' }
    }
}

# ------------------------------------------------------------------ запись
$script:state = 'idle'
$script:wav = Join-Path $env:TEMP 'voicetype_rec.wav'
$script:target = [IntPtr]::Zero
$script:startedAt = $null

function Start-Rec {
    $script:target = [VT.Win]::GetForegroundWindow()
    Remove-Item $script:wav -Force -ErrorAction SilentlyContinue
    [void][VT.Win]::Mci('close vtrec')
    $r = [VT.Win]::Mci('open new type waveaudio alias vtrec')
    if ($r -like 'MCI_ERR*') { Notify 'VoiceType' 'Микрофон недоступен' 'Error'; return }
    foreach ($p in 'time format ms', 'bitspersample 16', 'channels 1',
                   'samplespersec 16000', 'bytespersec 32000', 'alignment 2') {
        [void][VT.Win]::Mci("set vtrec $p")
    }
    [void][VT.Win]::Mci('record vtrec')
    $script:startedAt = Get-Date
    [console]::Beep(880, 60)
    Set-State 'rec'
}

function Stop-Rec {
    [void][VT.Win]::Mci('stop vtrec')
    [void][VT.Win]::Mci("save vtrec `"$($script:wav)`"")
    [void][VT.Win]::Mci('close vtrec')
    [console]::Beep(660, 60)
    $secs = ((Get-Date) - $script:startedAt).TotalSeconds
    if ($secs -lt 0.5 -or -not (Test-Path $script:wav)) { Set-State 'idle'; return }
    Set-State 'busy'
    try { Send-And-Insert } catch { Notify 'VoiceType' "Ошибка: $($_.Exception.Message)" 'Error' }
    Set-State 'idle'
}

function Cancel-Rec {
    [void][VT.Win]::Mci('stop vtrec')
    [void][VT.Win]::Mci('close vtrec')
    Remove-Item $script:wav -Force -ErrorAction SilentlyContinue
    Set-State 'idle'
}

function Send-And-Insert {
    $client = [System.Net.Http.HttpClient]::new()
    $client.Timeout = [TimeSpan]::FromSeconds(120)
    $form = [System.Net.Http.MultipartFormDataContent]::new()
    $bytes = [IO.File]::ReadAllBytes($script:wav)
    $file = [System.Net.Http.ByteArrayContent]::new($bytes)
    $file.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('audio/wav')
    $form.Add($file, 'audio', 'dictation.wav')
    $form.Add([System.Net.Http.StringContent]::new($cfg.mode), 'mode')
    $form.Add([System.Net.Http.StringContent]::new($cfg.lang), 'lang')
    $form.Add([System.Net.Http.StringContent]::new([VT.Win]::ForegroundApp()), 'context')

    $url = ($cfg.server.TrimEnd('/')) + '/v1/dictate'
    $req = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $url)
    $req.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $cfg.token)
    $req.Content = $form

    $task = $client.SendAsync($req)
    while (-not $task.IsCompleted) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 40 }
    $resp = $task.Result
    $body = $resp.Content.ReadAsStringAsync().Result
    $client.Dispose()
    Remove-Item $script:wav -Force -ErrorAction SilentlyContinue
    if (-not $resp.IsSuccessStatusCode) { throw "сервер вернул $([int]$resp.StatusCode) $body" }

    $text = ($body | ConvertFrom-Json).text
    if ([string]::IsNullOrWhiteSpace($text)) { Notify 'VoiceType' 'Ничего не распознано'; return }
    Insert-Text $text
}

# Обращения к Windows вынесены в обёртки: так их подменяет тестовый прогон
# (tests/Test-VoiceType.ps1), который гоняет логику на Linux, без Windows.
function Get-Clip {
    if ([System.Windows.Forms.Clipboard]::ContainsText()) { [System.Windows.Forms.Clipboard]::GetText() } else { $null }
}
function Set-Clip($text) { try { [System.Windows.Forms.Clipboard]::SetText($text) } catch {} }
function Send-Paste { [System.Windows.Forms.SendKeys]::SendWait('^v') }
function Focus-Target {
    if ($script:target -ne [IntPtr]::Zero) { [void][VT.Win]::SetForegroundWindow($script:target) }
}

function Insert-Text($text) {
    $prev = $null
    if (-not $script:keepClip) { $prev = Get-Clip }
    # Буфер заполняем всегда — это запасной путь, если вставка не попала в поле.
    Set-Clip $text

    if (-not $script:autoPaste) {
        Notify 'VoiceType' 'Текст в буфере — нажмите Ctrl+V'
        return
    }
    Focus-Target
    Start-Sleep -Milliseconds 120
    Send-Paste
    # Прежнее содержимое возвращаем, только если пользователь сам это включил:
    # иначе Ctrl+V после неудачной вставки вернёт не диктовку, а старый буфер.
    if ($null -ne $prev) {
        Start-Sleep -Milliseconds 400
        Set-Clip $prev
    }
}

# ------------------------------------------------------------------ окно настроек
function Set-Prop($o, $name, $value) {
    if ($o.PSObject.Properties[$name]) { $o.$name = $value }
    else { $o | Add-Member -NotePropertyName $name -NotePropertyValue $value -Force }
}

function Save-Config {
    [ordered]@{
        server  = $cfg.server
        token   = $cfg.token
        mode    = $cfg.mode
        lang    = $cfg.lang
        trigger = [ordered]@{
            type        = $trgType
            key         = $trgKey
            doubleTapMs = $trgDouble
            holdMinMs   = $trgHold
            swallowKey  = $trgSwallow
        }
        autoPaste        = $script:autoPaste
        restoreClipboard = (-not $script:keepClip)
    } | ConvertTo-Json -Depth 5 | Set-Content -Path $cfgPath -Encoding UTF8
}

function Restart-App {
    $cmd = Join-Path $here 'VoiceType.cmd'
    if (Test-Path $cmd) {
        Start-Process -FilePath $cmd
    } else {
        Start-Process powershell.exe -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass',
            '-WindowStyle', 'Hidden', '-STA', '-File', (Join-Path $here 'VoiceType.ps1')
    }
    $tray.Visible = $false
    [System.Windows.Forms.Application]::ExitThread()
}

function New-Label($text, $x, $y, $w = 150) {
    $l = [System.Windows.Forms.Label]::new()
    $l.Text = $text; $l.Left = $x; $l.Top = $y + 3; $l.Width = $w; $l.AutoSize = $false
    $l
}

function Show-Settings {
    $f = [System.Windows.Forms.Form]::new()
    $f.Text = 'VoiceType — настройки'
    $f.ClientSize = [System.Drawing.Size]::new(470, 560)
    $f.FormBorderStyle = 'FixedDialog'
    $f.MaximizeBox = $false; $f.MinimizeBox = $false
    $f.StartPosition = 'CenterScreen'
    $f.Font = [System.Drawing.Font]::new('Segoe UI', 9)

    $y = 14
    # --- сервер и токен ---
    $f.Controls.Add((New-Label 'Сервер' 14 $y))
    $tbServer = [System.Windows.Forms.TextBox]::new()
    $tbServer.Left = 170; $tbServer.Top = $y; $tbServer.Width = 280; $tbServer.Text = [string]$cfg.server
    $f.Controls.Add($tbServer); $y += 32

    $f.Controls.Add((New-Label 'Токен устройства' 14 $y))
    $tbToken = [System.Windows.Forms.TextBox]::new()
    $tbToken.Left = 170; $tbToken.Top = $y; $tbToken.Width = 280; $tbToken.Text = [string]$cfg.token
    $f.Controls.Add($tbToken); $y += 30

    $btnCab = [System.Windows.Forms.Button]::new()
    $btnCab.Text = 'Взять токен в личном кабинете'
    $btnCab.Left = 170; $btnCab.Top = $y; $btnCab.Width = 280; $btnCab.Height = 26
    $btnCab.add_Click({ Start-Process ($tbServer.Text.TrimEnd('/')) })
    $f.Controls.Add($btnCab); $y += 40

    # --- обработка ---
    $f.Controls.Add((New-Label 'Обработка текста' 14 $y))
    $cbMode = [System.Windows.Forms.ComboBox]::new()
    $cbMode.Left = 170; $cbMode.Top = $y; $cbMode.Width = 280; $cbMode.DropDownStyle = 'DropDownList'
    $modes = [ordered]@{ 'clean' = 'Чистить речь и пунктуацию'
                         'punct' = 'Только пунктуация'
                         'raw'   = 'Как распозналось' }
    foreach ($m in $modes.Values) { [void]$cbMode.Items.Add($m) }
    $cbMode.SelectedItem = $modes[[string](Prop $cfg 'mode' 'clean')]
    $f.Controls.Add($cbMode); $y += 32

    $f.Controls.Add((New-Label 'Язык диктовки' 14 $y))
    $cbLang = [System.Windows.Forms.ComboBox]::new()
    $cbLang.Left = 170; $cbLang.Top = $y; $cbLang.Width = 280; $cbLang.DropDownStyle = 'DropDownList'
    $langs = [ordered]@{ 'ru' = 'Русский'; 'tr' = 'Türkçe'; 'en' = 'English'; 'auto' = 'Определять автоматически' }
    foreach ($l in $langs.Values) { [void]$cbLang.Items.Add($l) }
    $cbLang.SelectedItem = $langs[[string](Prop $cfg 'lang' 'ru')]
    $f.Controls.Add($cbLang); $y += 42

    # --- запуск записи ---
    $gb = [System.Windows.Forms.GroupBox]::new()
    $gb.Text = 'Как включать запись'
    $gb.Left = 14; $gb.Top = $y; $gb.Width = 436; $gb.Height = 190
    $gy = 26

    $gb.Controls.Add((New-Label 'Способ' 14 $gy 140))
    $cbType = [System.Windows.Forms.ComboBox]::new()
    $cbType.Left = 156; $cbType.Top = $gy; $cbType.Width = 262; $cbType.DropDownStyle = 'DropDownList'
    $types = [ordered]@{ 'double' = 'Двойное нажатие клавиши'
                         'hold'   = 'Удерживать клавишу (как рация)'
                         'combo'  = 'Сочетание клавиш' }
    foreach ($t in $types.Values) { [void]$cbType.Items.Add($t) }
    $cbType.SelectedItem = $types[$trgType]
    $gb.Controls.Add($cbType); $gy += 32

    $gb.Controls.Add((New-Label 'Клавиша' 14 $gy 140))
    $cbKey = [System.Windows.Forms.ComboBox]::new()
    $cbKey.Left = 156; $cbKey.Top = $gy; $cbKey.Width = 262; $cbKey.DropDownStyle = 'DropDown'
    foreach ($k in 'Ctrl', 'RCtrl', 'Alt', 'RAlt', 'Shift', 'RShift', 'CapsLock', 'F8', 'F9',
                   'Ctrl+Alt+Space', 'Ctrl+Shift+D', 'Win+J') { [void]$cbKey.Items.Add($k) }
    $cbKey.Text = $trgKey
    $gb.Controls.Add($cbKey); $gy += 32

    $lblDbl = New-Label 'Окно двойного нажатия, мс' 14 $gy 140
    $gb.Controls.Add($lblDbl)
    $numDbl = [System.Windows.Forms.NumericUpDown]::new()
    $numDbl.Left = 156; $numDbl.Top = $gy; $numDbl.Width = 90
    $numDbl.Minimum = 150; $numDbl.Maximum = 900; $numDbl.Increment = 25; $numDbl.Value = $trgDouble
    $gb.Controls.Add($numDbl); $gy += 32

    $lblHold = New-Label 'Минимум удержания, мс' 14 $gy 140
    $gb.Controls.Add($lblHold)
    $numHold = [System.Windows.Forms.NumericUpDown]::new()
    $numHold.Left = 156; $numHold.Top = $gy; $numHold.Width = 90
    $numHold.Minimum = 0; $numHold.Maximum = 2000; $numHold.Increment = 50; $numHold.Value = $trgHold
    $gb.Controls.Add($numHold); $gy += 30

    $chkSwallow = [System.Windows.Forms.CheckBox]::new()
    $chkSwallow.Text = 'Клавиша работает только на диктовку'
    $chkSwallow.Left = 156; $chkSwallow.Top = $gy; $chkSwallow.Width = 262
    $chkSwallow.Checked = $trgSwallow
    $gb.Controls.Add($chkSwallow)

    # Лишние поля прячем: у каждого способа свои настройки.
    $sync = {
        $sel = $cbType.SelectedItem
        $isDouble = ($sel -eq $types['double'])
        $isHold = ($sel -eq $types['hold'])
        $lblDbl.Enabled = $isDouble;  $numDbl.Enabled = $isDouble
        $lblHold.Enabled = $isHold;   $numHold.Enabled = $isHold
        $chkSwallow.Enabled = $isHold
    }
    $cbType.add_SelectedIndexChanged($sync)
    & $sync
    $f.Controls.Add($gb); $y += 202

    # --- буфер обмена ---
    $chkAuto = [System.Windows.Forms.CheckBox]::new()
    $chkAuto.Text = 'Вставлять текст туда, где стоит курсор'
    $chkAuto.Left = 14; $chkAuto.Top = $y; $chkAuto.Width = 436
    $chkAuto.Checked = $script:autoPaste
    $f.Controls.Add($chkAuto); $y += 26

    $chkKeep = [System.Windows.Forms.CheckBox]::new()
    $chkKeep.Text = 'Оставлять распознанный текст в буфере (вставить по Ctrl+V)'
    $chkKeep.Left = 14; $chkKeep.Top = $y; $chkKeep.Width = 436
    $chkKeep.Checked = $script:keepClip
    $f.Controls.Add($chkKeep); $y += 38

    # --- кнопки ---
    $btnOk = [System.Windows.Forms.Button]::new()
    $btnOk.Text = 'Сохранить и перезапустить'; $btnOk.Left = 170; $btnOk.Top = $y
    $btnOk.Width = 180; $btnOk.Height = 30; $btnOk.DialogResult = 'OK'
    $f.Controls.Add($btnOk)

    $btnCancel = [System.Windows.Forms.Button]::new()
    $btnCancel.Text = 'Отмена'; $btnCancel.Left = 360; $btnCancel.Top = $y
    $btnCancel.Width = 90; $btnCancel.Height = 30; $btnCancel.DialogResult = 'Cancel'
    $f.Controls.Add($btnCancel)
    $f.AcceptButton = $btnOk; $f.CancelButton = $btnCancel

    if ($f.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { $f.Dispose(); return }

    Set-Prop $cfg 'server' ($tbServer.Text.Trim().TrimEnd('/'))
    Set-Prop $cfg 'token'  ($tbToken.Text.Trim())
    Set-Prop $cfg 'mode'   ($modes.Keys | Where-Object { $modes[$_] -eq $cbMode.SelectedItem })
    Set-Prop $cfg 'lang'   ($langs.Keys | Where-Object { $langs[$_] -eq $cbLang.SelectedItem })
    $script:trgType   = ($types.Keys | Where-Object { $types[$_] -eq $cbType.SelectedItem })
    $script:trgKey    = $cbKey.Text.Trim()
    $script:trgDouble = [int]$numDbl.Value
    $script:trgHold   = [int]$numHold.Value
    $script:trgSwallow = [bool]$chkSwallow.Checked
    $script:autoPaste = [bool]$chkAuto.Checked
    $script:keepClip  = [bool]$chkKeep.Checked
    $f.Dispose()
    Save-Config
    Restart-App
}

# ------------------------------------------------------------------ триггер
# Коды клавиш. Для модификаторов берём обе стороны: 'Ctrl' — и левый, и правый.
function Key-Codes($name) {
    switch ($name.Trim().ToLower()) {
        'ctrl'     { return @(0xA2, 0xA3) }
        'lctrl'    { return @(0xA2) }
        'rctrl'    { return @(0xA3) }
        'alt'      { return @(0xA4, 0xA5) }
        'lalt'     { return @(0xA4) }
        'ralt'     { return @(0xA5) }
        'shift'    { return @(0xA0, 0xA1) }
        'lshift'   { return @(0xA0) }
        'rshift'   { return @(0xA1) }
        'win'      { return @(0x5B, 0x5C) }
        'caps'     { return @(0x14) }
        'capslock' { return @(0x14) }
        'space'    { return @(0x20) }
        'tab'      { return @(0x09) }
        'enter'    { return @(0x0D) }
        'esc'      { return @(0x1B) }
        'escape'   { return @(0x1B) }
        'insert'   { return @(0x2D) }
        'delete'   { return @(0x2E) }
        'home'     { return @(0x24) }
        'end'      { return @(0x23) }
        'pageup'   { return @(0x21) }
        'pagedown' { return @(0x22) }
        default {
            $n = $name.Trim()
            # F1…F24
            if ($n -match '^[Ff]([0-9]{1,2})$' -and [int]$Matches[1] -ge 1 -and [int]$Matches[1] -le 24) {
                return @(0x70 + [int]$Matches[1] - 1)
            }
            # одиночные буквы и цифры совпадают со своими ASCII-кодами
            if ($n -match '^[A-Za-z0-9]$') { return @([int][char]($n.ToUpper())) }
            try { return @([int][System.Enum]::Parse([System.Windows.Forms.Keys], $n, $true)) }
            catch { throw "Неизвестная клавиша: $name" }
        }
    }
}

# Обобщённый код модификатора — им проверяем «зажато ли».
function Mod-Code($name) {
    switch ($name.Trim().ToLower()) {
        'ctrl'   { 0x11 }
        'lctrl'  { 0xA2 }
        'rctrl'  { 0xA3 }
        'alt'    { 0x12 }
        'lalt'   { 0xA4 }
        'ralt'   { 0xA5 }
        'shift'  { 0x10 }
        'lshift' { 0xA0 }
        'rshift' { 0xA1 }
        'win'    { 0x5B }
        default  { $null }
    }
}

function Parse-Combo($s) {
    $mod = 0; $key = $null
    foreach ($p in $s -split '\+') {
        switch ($p.Trim().ToLower()) {
            'alt'   { $mod = $mod -bor 1 }
            'ctrl'  { $mod = $mod -bor 2 }
            'shift' { $mod = $mod -bor 4 }
            'win'   { $mod = $mod -bor 8 }
            default { $key = (Key-Codes $p)[0] }   # общая таблица кодов, одна на все режимы
        }
    }
    @{ mod = [uint32]$mod; vk = [uint32][int]$key }
}

# Что делать по сигналу от триггера. Состояние 'busy' игнорируем — идёт распознавание.
function On-Trigger($what) {
    switch ($what) {
        'TOGGLE' { if ($script:state -eq 'idle') { Start-Rec } elseif ($script:state -eq 'rec') { Stop-Rec } }
        'DOWN'   { if ($script:state -eq 'idle') { Start-Rec } }
        'UP'     { if ($script:state -eq 'rec')  { Stop-Rec } }
        'CANCEL' { if ($script:state -eq 'rec')  { Cancel-Rec } }
    }
}

$script:hk = $null
if ($trgType -eq 'combo') {
    # Сочетание держим на RegisterHotKey: система сама не пустит его в чужое окно.
    $h = Parse-Combo $trgKey
    try {
        $script:hk = [VT.HotKey]::new($h.mod, $h.vk)
    } catch {
        $tray.Visible = $false
        [System.Windows.Forms.MessageBox]::Show(
            "$($_.Exception.Message)`nПоменяйте trigger.key в config.json") | Out-Null
        exit
    }
    $script:hk.add_Pressed({ On-Trigger 'TOGGLE' })
} else {
    # Двойное нажатие / удержание: последняя часть — сама клавиша, остальные должны быть зажаты.
    $parts = @($trgKey -split '\+' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($parts.Count -eq 0) { $parts = @('Ctrl') }
    $keyName = $parts[-1]
    $modNames = if ($parts.Count -gt 1) { $parts[0..($parts.Count - 2)] } else { @() }
    try {
        $keyCodes = @(Key-Codes $keyName)
        $modCodes = @($modNames | ForEach-Object { Mod-Code $_ } | Where-Object { $_ })
    } catch {
        $tray.Visible = $false
        [System.Windows.Forms.MessageBox]::Show(
            "$($_.Exception.Message)`nИсправьте trigger.key в config.json") | Out-Null
        exit
    }
    $modeNum = if ($trgType -eq 'hold') { 2 } else { 1 }
    # Удержание модификатора глушим, иначе Ctrl или CapsLock сработают в самом приложении.
    $swallow = $trgSwallow -and $modeNum -eq 2
    [VT.Trig]::Start($modeNum, [int[]]$keyCodes, [int[]]$modCodes, $trgDouble, $trgHold, $swallow)

    $pump = [System.Windows.Forms.Timer]::new()
    $pump.Interval = 25
    $pump.add_Tick({
        while ($true) {
            $e = [VT.Trig]::Next()
            if (-not $e) { break }
            On-Trigger $e
        }
    })
    $pump.Start()
}

if (-not $cfg.token) {
    # Первый запуск: токена нет — сразу показываем настройки, а не молчим в трее.
    Show-Settings
    if (-not $cfg.token) { Notify 'VoiceType' 'Токен не задан — откройте «Настройки…» в трее' 'Warning' }
}

Notify 'VoiceType запущен' "Диктовка: $trgLabel"
[System.Windows.Forms.Application]::Run([System.Windows.Forms.ApplicationContext]::new())
