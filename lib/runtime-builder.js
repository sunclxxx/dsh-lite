import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { execFile, spawn } from "node:child_process";
import { fileURLToPath } from "node:url";
import { getRuntimeDir, legacyRuntimeDirs } from "./defaults.js";
import { ensureHarnessShortcutIcon } from "./harness-icon.js";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const SDK_VERSION = "1.0.4370.26";
const SDK_FILES = {
  "Microsoft.Web.WebView2.Core.dll": "43319abb99f77a74cc7e05c987e8e3dc9029bfd95bb2bbb9eef61c4976998313",
  "Microsoft.Web.WebView2.WinForms.dll": "ad7fa76950f997368c17e8cc83cbaa2e75f8f9b4e66ad793ced7db82cb66caec",
  "WebView2Loader.dll": "37996d81f0f3a13e93549f74f722fce25d70b00e93e4a470c34b75d7231bfd1d"
};
const ICON_GEN_VERSION = "v7-dsh-webdesk-slim-pixel";
// Retain the Windows toast identity across the rename to keep notification preferences.
const APP_AUMID = "DeepSeekHarness.Desk";
const TOAST_ACTIVATOR_CLSID = "{D6F2D7A3-7203-44C2-A466-4203F6B54113}";
const PKG_ROOT = path.resolve(__dirname, "..");
const NATIVE_DIR = path.join(PKG_ROOT, "native");
const RELAY_SOURCE = path.join(NATIVE_DIR, "relay", "McpRelay.cs");
const SOURCE_ICO = path.join(NATIVE_DIR, "tray.ico");

function getNativeSourceFiles() {
  if (!fs.existsSync(NATIVE_DIR)) return [];
  return fs
    .readdirSync(NATIVE_DIR, { withFileTypes: true })
    .filter((ent) => ent.isFile() && ent.name.toLowerCase().endsWith(".cs"))
    .map((ent) => ent.name)
    .sort((a, b) => a.localeCompare(b, "en"))
    .map((name) => path.join(NATIVE_DIR, name));
}

const SHORTCUT_FOLDERS = { startMenu: "Programs", startup: "Startup", desktop: "Desktop" };

function shortcutScriptPrelude() {
  return `
$ErrorActionPreference = 'Stop'
. ${psQuote(path.join(__dirname, "shortcut-paths.ps1"))}
$exe = ${psQuote(getTrayExePath())}
$wsh = New-Object -ComObject WScript.Shell
`;
}

function runPowerShell(script, timeoutMs = 120000) {
  return new Promise((resolve, reject) => {
    const encoded = Buffer.from(script, "utf16le").toString("base64");
    execFile(
      "powershell.exe",
      ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded],
      { windowsHide: true, timeout: timeoutMs, maxBuffer: 4 * 1024 * 1024 },
      (err, stdout, stderr) => {
        if (err) {
          const detail = (stderr || stdout || err.message || "").trim();
          reject(new Error(detail || `PowerShell exited with code ${err.code}`));
          return;
        }
        resolve({ stdout: String(stdout || ""), stderr: String(stderr || "") });
      }
    );
  });
}

function psQuote(value) {
  return `'${String(value).replace(/'/g, "''")}'`;
}

export function getTrayExePath() {
  return path.join(getRuntimeDir(), "DshWebDesk.exe");
}

async function ensureOfficialAppIcon(runtimeDir) {
  const appIcoPath = path.join(runtimeDir, "app.ico");
  const appPngPath = path.join(runtimeDir, "app-256.png");
  const logoLightPath = path.join(runtimeDir, "logo-light.png");
  const logoDarkPath = path.join(runtimeDir, "logo-dark.png");
  const trayIcoPath = path.join(runtimeDir, "tray.ico");
  const customIco = path.join(runtimeDir, "custom.ico");

  if (fs.existsSync(SOURCE_ICO)) {
    fs.copyFileSync(SOURCE_ICO, trayIcoPath);
  }

  const hasCustomIco = fs.existsSync(customIco);

  // Generate crisp hand-crafted slim pixel-art whale icons natively with zero external image dependency:
  // - app.ico (16/24/32/48 DIB + 256 PNG): stepped pixel-art rounded-square card + slim pixel whale
  // - app-256.png: 256x256 PNG for Windows 11 native Toast Notification IconUri & splash
  // - logo-light.png / logo-dark.png (20x20): transparent slim pixel-art whale mark for native titlebar
  const script = `
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$outIco        = ${psQuote(appIcoPath)}
$outPng256     = ${psQuote(appPngPath)}
$outLogoLight  = ${psQuote(logoLightPath)}
$outLogoDark   = ${psQuote(logoDarkPath)}
$skipIco       = ${hasCustomIco ? "$true" : "$false"}

function Is-InsidePixelSquircle([int]$x, [int]$y, [int]$grid) {
    if ($x -lt 0 -or $y -lt 0 -or $x -ge $grid -or $y -ge $grid) { return $false }
    $dx = [Math]::Min($x, $grid - 1 - $x)
    $dy = [Math]::Min($y, $grid - 1 - $y)
    # Classic stepped pixel-art rounded-square corner cutouts
    if ($grid -ge 30) {
        $cuts = @(5, 3, 2, 1, 1)
    } elseif ($grid -ge 22) {
        $cuts = @(3, 2, 1)
    } else {
        $cuts = @(2, 1)
    }
    if ($dy -lt $cuts.Length -and $dx -lt $cuts[$dy]) { return $false }
    return $true
}

function Render-PixelSprite([string[]]$rows, [int]$grid, [int]$offX, [int]$offY, [bool]$logoOnly, [bool]$invertForDark) {
    $out = New-Object System.Drawing.Bitmap($grid, $grid, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $whaleDark   = if ($invertForDark) { [System.Drawing.Color]::FromArgb(255, 240, 242, 246) } else { [System.Drawing.Color]::FromArgb(255, 28, 32, 41) }
    $whaleMid    = if ($invertForDark) { [System.Drawing.Color]::FromArgb(255, 192, 198, 212) } else { [System.Drawing.Color]::FromArgb(255, 66, 74, 92) }
    $outlineTop  = [System.Drawing.Color]::FromArgb(255, 58, 66, 82)
    $outlineSide = [System.Drawing.Color]::FromArgb(255, 44, 50, 64)
    $outlineBot  = [System.Drawing.Color]::FromArgb(255, 28, 32, 41)
    $bevelHi     = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)
    $bevelShade  = [System.Drawing.Color]::FromArgb(255, 206, 214, 228)
    $bevelSoft   = [System.Drawing.Color]::FromArgb(255, 232, 237, 246)
    $cardBg      = [System.Drawing.Color]::FromArgb(255, 248, 250, 253)
    $cardTint    = [System.Drawing.Color]::FromArgb(255, 239, 243, 249)

    for ($y = 0; $y -lt $grid; $y++) {
        for ($x = 0; $x -lt $grid; $x++) {
            $ch = '.'
            $sy = $y - $offY
            $sx = $x - $offX
            if ($sy -ge 0 -and $sy -lt $rows.Length) {
                $r = $rows[$sy]
                if ($sx -ge 0 -and $sx -lt $r.Length) { $ch = $r[$sx] }
            }

            if ($logoOnly) {
                if ($ch -eq '#') {
                    $out.SetPixel($x, $y, $whaleDark)
                } elseif ($ch -eq 'm') {
                    $out.SetPixel($x, $y, $whaleMid)
                } else {
                    $out.SetPixel($x, $y, [System.Drawing.Color]::Transparent)
                }
                continue
            }

            if (-not (Is-InsidePixelSquircle $x $y $grid)) {
                $out.SetPixel($x, $y, [System.Drawing.Color]::Transparent)
                continue
            }

            $outUp    = -not (Is-InsidePixelSquircle $x ($y - 1) $grid)
            $outDown  = -not (Is-InsidePixelSquircle $x ($y + 1) $grid)
            $outLeft  = -not (Is-InsidePixelSquircle ($x - 1) $y $grid)
            $outRight = -not (Is-InsidePixelSquircle ($x + 1) $y $grid)
            if ($outUp -or $outDown -or $outLeft -or $outRight) {
                if ($outDown) {
                    $out.SetPixel($x, $y, $outlineBot)
                } elseif ($outUp -and -not ($outLeft -or $outRight)) {
                    $out.SetPixel($x, $y, $outlineTop)
                } else {
                    $out.SetPixel($x, $y, $outlineSide)
                }
                continue
            }

            # Inner pixel-art bevel (1px top/left highlight, bottom/right retro pixel shadow)
            $nearDown  = -not (Is-InsidePixelSquircle $x ($y + 2) $grid)
            $nearRight = -not (Is-InsidePixelSquircle ($x + 2) $y $grid)
            $nearUp    = -not (Is-InsidePixelSquircle $x ($y - 2) $grid)
            $nearLeft  = -not (Is-InsidePixelSquircle ($x - 2) $y $grid)
            $nearDown2 = ($grid -ge 28) -and (-not (Is-InsidePixelSquircle $x ($y + 3) $grid))

            if ($ch -eq '#') {
                $out.SetPixel($x, $y, $whaleDark)
            } elseif ($ch -eq 'm') {
                $out.SetPixel($x, $y, $whaleMid)
            } elseif ($nearDown) {
                $out.SetPixel($x, $y, $bevelShade)
            } elseif ($nearRight -or $nearDown2) {
                $out.SetPixel($x, $y, $bevelSoft)
            } elseif ($nearUp -or $nearLeft) {
                $out.SetPixel($x, $y, $bevelHi)
            } elseif ($grid -ge 24 -and (($y - $x) -gt ($grid * 0.35)) -and ((($x + $y) % 2) -eq 0)) {
                # Subtle bottom-left checkerboard pixel dither
                $out.SetPixel($x, $y, $cardTint)
            } else {
                $out.SetPixel($x, $y, $cardBg)
            }
        }
    }
    return $out
}

# Hand-crafted slim pixel-art whale sprites aligned per native resolution
$sprite32 = @(
    '................#.......',
    '...........m##..##.....#',
    '....m########m..###..###',
    '..##########.....######m',
    '.###m....#####....####..',
    '.##.......#####..####...',
    '.#.........#########....',
    '.#..........##..###.....',
    '.m#......#...######.....',
    '..##.....##...######m...',
    '...##m..####.####.m##...',
    '.....##########.........'
)

$sprite24 = @(
    '............#.....',
    '.......m##..##...#',
    '..m######...##.###',
    '.########....####.',
    '##....####...###..',
    '#......########...',
    '#.......##..##....',
    'm#...#...#####m...',
    '.##..##..###.##...',
    '...########.......'
)

$sprite16 = @(
    '....##..#..#',
    '.#####..####',
    '##..###..##.',
    '#....#####..',
    '#..#..#.##..',
    'm#######m#..',
    '..#####.....'
)

function Scale-Nearest([System.Drawing.Bitmap]$bmp, [int]$target) {
    if ($bmp.Width -eq $target -and $bmp.Height -eq $target) {
        return $bmp.Clone()
    }
    $res = New-Object System.Drawing.Bitmap($target, $target, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($res)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($bmp, 0, 0, $target, $target)
    $g.Dispose()
    return $res
}

function To-DibBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $xorSize = $w * $h * 4
    $andStride = [int]([Math]::Ceiling($w / 32.0)) * 4
    $andSize = $andStride * $h
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([UInt32]40)
    $bw.Write([Int32]$w)
    $bw.Write([Int32]($h * 2))
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]0)
    $bw.Write([UInt32]($xorSize + $andSize))
    $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([Byte]$c.B); $bw.Write([Byte]$c.G); $bw.Write([Byte]$c.R); $bw.Write([Byte]$c.A)
        }
    }
    $andBuf = New-Object byte[] $andSize
    $bw.Write($andBuf)
    $bw.Flush()
    [byte[]]$out = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    return ,$out
}

function To-PngBytes([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [byte[]]$out = $ms.ToArray()
    $ms.Dispose()
    return ,$out
}

# Save transparent 20x20 slim pixel-art whale logo-only PNGs for native top-left titlebar
$logoL = Render-PixelSprite $sprite24 20 1 5 $true $false
$logoL.Save($outLogoLight, [System.Drawing.Imaging.ImageFormat]::Png)
$logoL.Dispose()

$logoD = Render-PixelSprite $sprite24 20 1 5 $true $true
$logoD.Save($outLogoDark, [System.Drawing.Imaging.ImageFormat]::Png)
$logoD.Dispose()

# Build crisp native-aligned pixel grids for 256px PNG & multi-frame ICO
$g32 = Render-PixelSprite $sprite32 32 4 10 $false $false
$g256 = Scale-Nearest $g32 256
$g256.Save($outPng256, [System.Drawing.Imaging.ImageFormat]::Png)

if (-not $skipIco) {
    $g16 = Render-PixelSprite $sprite16 16 2 5 $false $false
    $g24 = Render-PixelSprite $sprite24 24 3 7 $false $false
    $g48 = Scale-Nearest $g24 48

    $sizes = @(16, 24, 32, 48, 256)
    $frames = New-Object System.Collections.ArrayList
    [void]$frames.Add((To-DibBytes $g16))
    [void]$frames.Add((To-DibBytes $g24))
    [void]$frames.Add((To-DibBytes $g32))
    [void]$frames.Add((To-DibBytes $g48))
    [void]$frames.Add((To-PngBytes $g256))

    $g16.Dispose(); $g24.Dispose(); $g48.Dispose()

    $fs = [System.IO.File]::Create($outIco)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]
        [byte[]]$data = $frames[$i]
        $bw.Write([Byte]$(if ($sz -ge 256) { 0 } else { $sz }))
        $bw.Write([Byte]$(if ($sz -ge 256) { 0 } else { $sz }))
        $bw.Write([Byte]0); $bw.Write([Byte]0)
        $bw.Write([UInt16]1); $bw.Write([UInt16]32)
        $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
        $offset += $data.Length
    }
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        [byte[]]$data = $frames[$i]
        $bw.Write($data)
    }
    $bw.Flush(); $bw.Dispose(); $fs.Dispose()
}

$g32.Dispose(); $g256.Dispose()
`;
  await runPowerShell(script, 30000);

  if (hasCustomIco) {
    fs.copyFileSync(customIco, appIcoPath);
  }
  return fs.existsSync(appIcoPath) ? appIcoPath : null;
}

export async function flushWindowsIconCache() {
  if (process.platform !== "win32") return;
  const script = `
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class ShellIconRefresh {
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
"@
[ShellIconRefresh]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
$ie4 = Join-Path $env:SystemRoot "System32\\ie4uinit.exe"
if (Test-Path $ie4) { Start-Process -FilePath $ie4 -ArgumentList "-show" -WindowStyle Hidden -ErrorAction SilentlyContinue }
`;
  try {
    await runPowerShell(script, 15000);
  } catch {
    // best-effort cache refresh
  }
}

export function getSourceFingerprint() {
  const csFiles = getNativeSourceFiles();
  if (csFiles.length === 0) return "";
  const hash = crypto.createHash("sha256");
  hash.update(ICON_GEN_VERSION);
  hash.update(fs.readFileSync(RELAY_SOURCE));
  hash.update(SDK_VERSION);
  for (const filePath of csFiles) {
    hash.update(path.basename(filePath));
    hash.update(fs.readFileSync(filePath));
  }
  if (fs.existsSync(SOURCE_ICO)) {
    hash.update(fs.readFileSync(SOURCE_ICO));
  }
  const customIcon = path.join(getRuntimeDir(), "custom.ico");
  if (fs.existsSync(customIcon)) hash.update(fs.readFileSync(customIcon));
  return hash.digest("hex").slice(0, 16);
}

export function getRuntimeStatus() {
  const runtimeDir = getRuntimeDir();
  const exePath = getTrayExePath();
  const metaPath = path.join(runtimeDir, "build-meta.json");
  const hasWebView2Dlls = hasMatchingSdk(runtimeDir);

  let builtHash = "";
  try {
    if (fs.existsSync(metaPath)) {
      builtHash = JSON.parse(fs.readFileSync(metaPath, "utf8")).sourceHash || "";
    }
  } catch {
    builtHash = "";
  }

  const currentHash = getSourceFingerprint();
  const exeExists = fs.existsSync(exePath) && fs.existsSync(path.join(runtimeDir, "DshMcpRelay.exe"));

  return {
    platform: process.platform,
    supported: process.platform === "win32",
    runtimeDir,
    exePath,
    exeReady: exeExists && hasWebView2Dlls,
    needsRebuild: !exeExists || !hasWebView2Dlls || (currentHash && builtHash !== currentHash),
    hasWebView2Dlls
  };
}

function hasMatchingSdk(dir) {
  return Object.entries(SDK_FILES).every(([name, digest]) => {
    try {
      return crypto.createHash("sha256").update(fs.readFileSync(path.join(dir, name))).digest("hex") === digest;
    } catch { return false; }
  });
}

async function ensureWebView2Dlls(runtimeDir) {
  if (hasMatchingSdk(runtimeDir)) return;
  const source = [NATIVE_DIR, ...legacyRuntimeDirs()].find(hasMatchingSdk);
  const copy = dir => {
    for (const name of Object.keys(SDK_FILES)) {
      fs.copyFileSync(path.join(dir, name), path.join(runtimeDir, name));
    }
  };
  if (source) return copy(source);

  // Extract only the three x64/.NET Framework SDK files, then verify them before use.
  const staging = fs.mkdtempSync(path.join(runtimeDir, "sdk-"));
  try {
    await runPowerShell(`
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$dir = ${psQuote(staging)}
$ver = '${SDK_VERSION}'
$url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$ver/microsoft.web.webview2.$ver.nupkg"
$zip = Join-Path $dir 'sdk.zip'
Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing -TimeoutSec 60
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
  foreach ($name in @('lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.WinForms.dll','runtimes/win-x64/native/WebView2Loader.dll')) {
    $entry = $archive.GetEntry($name)
    if (!$entry) { throw "Missing WebView2 SDK file: $name" }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $dir $entry.Name))
  }
} finally { $archive.Dispose() }
`, 120000);
    if (!hasMatchingSdk(staging)) throw new Error("WebView2 SDK verification failed.");
    copy(staging);
  } finally {
    fs.rmSync(staging, { recursive: true, force: true, maxRetries: 3 });
  }
}

// Several CLI or shortcut requests can arrive while the first build is running.
// Create the lock exclusively and recover only from a known dead owner.
async function acquireBuildLock(runtimeDir) {
  const file = path.join(runtimeDir, "build.lock");
  const owner = String(process.pid);
  const deadline = Date.now() + 240000;
  for (;;) {
    try {
      fs.writeFileSync(file, owner, { flag: "wx" });
      return () => fs.unlinkSync(file);
    } catch (err) {
      if (err.code !== "EEXIST") throw err;
    }
    try {
      const pid = Number(fs.readFileSync(file, "utf8"));
      if (Number.isSafeInteger(pid) && pid > 0) {
        try { process.kill(pid, 0); }
        catch (err) {
          if (err.code === "ESRCH" && fs.readFileSync(file, "utf8") === String(pid)) fs.unlinkSync(file);
        }
      } else if (Date.now() - fs.statSync(file).mtimeMs > 10000) {
        fs.unlinkSync(file);
      }
    } catch (err) {
      if (err.code !== "ENOENT") throw err;
    }
    if (Date.now() >= deadline) throw new Error("Timed out waiting for the active DSH WebDesk build.");
    await delay(150);
  }
}

function cachedBuild(runtimeDir) {
  const status = getRuntimeStatus();
  const assets = ["app.ico", "tray.ico", "app-256.png", "logo-light.png", "logo-dark.png"];
  return status.exeReady && !status.needsRebuild && assets.every(name => fs.existsSync(path.join(runtimeDir, name)));
}

export async function ensureTrayExecutable({ force = false } = {}) {
  if (process.platform !== "win32") {
    throw new Error("DSH WebDesk native shell is currently only supported on Windows.");
  }
  const csFiles = getNativeSourceFiles();
  if (csFiles.length === 0) {
    throw new Error(`Missing native C# source files in: ${NATIVE_DIR}`);
  }

  const runtimeDir = getRuntimeDir();
  fs.mkdirSync(runtimeDir, { recursive: true });

  // Migrate each asset once without overwriting changes made in WebDesk.
  for (const name of ["settings.json", "custom.ico"]) {
    const source = legacyRuntimeDirs().map(dir => path.join(dir, name)).find(file => fs.existsSync(file));
    const dest = path.join(runtimeDir, name);
    if (source && !fs.existsSync(dest)) {
      try { fs.copyFileSync(source, dest, fs.constants.COPYFILE_EXCL); }
      catch (err) { if (err.code !== "EEXIST") throw err; }
    }
  }

  const exePath = getTrayExePath();
  if (!force && cachedBuild(runtimeDir)) return { rebuilt: false, exePath };
  const unlock = await acquireBuildLock(runtimeDir);
  try {
    if (!force && cachedBuild(runtimeDir)) return { rebuilt: false, exePath };
    return await compileTray(runtimeDir, exePath, csFiles);
  } finally {
    unlock();
  }
}

async function compileTray(runtimeDir, exePath, csFiles) {
  const appIconPath = await ensureOfficialAppIcon(runtimeDir);
  await ensureWebView2Dlls(runtimeDir);
  const tmpExePath = path.join(runtimeDir, "DshWebDesk.new.exe");
  const tmpRelay = path.join(runtimeDir, "DshMcpRelay.new.exe");
  const relay = path.join(runtimeDir, "DshMcpRelay.exe");
  const wvCore = path.join(runtimeDir, "Microsoft.Web.WebView2.Core.dll");
  const wvWinForms = path.join(runtimeDir, "Microsoft.Web.WebView2.WinForms.dll");
  const csArgsPs = csFiles.map((filePath) => `$argsList += ${psQuote(filePath)}`).join("\n");

  const compileScript = `
$ErrorActionPreference = 'Stop'
$fw64 = 'C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319'
$csc = Join-Path $fw64 'csc.exe'
$wm = 'C:\\Windows\\System32\\WinMetadata'
if (-not (Test-Path $csc)) { throw 'Missing 64-bit .NET Framework csc.exe' }
$argsList = @(
  '/nologo',
  '/target:winexe',
  '/platform:x64',
  '/optimize+',
  '/warn:4',
  '/warnaserror',
  '/utf8output',
  ('/out:' + ${psQuote(tmpExePath)}),
  '/r:System.dll',
  '/r:System.Drawing.dll',
  '/r:System.Windows.Forms.dll',
  '/r:System.Web.Extensions.dll',
  ('/r:' + (Join-Path $fw64 'System.Runtime.dll')),
  ('/r:' + (Join-Path $fw64 'System.Runtime.WindowsRuntime.dll')),
  ('/r:' + (Join-Path $fw64 'System.Runtime.InteropServices.WindowsRuntime.dll')),
  ('/r:' + (Join-Path $wm 'Windows.UI.winmd')),
  ('/r:' + (Join-Path $wm 'Windows.Data.winmd')),
  ('/r:' + (Join-Path $wm 'Windows.Foundation.winmd')),
  ('/r:' + ${psQuote(wvCore)}),
  ('/r:' + ${psQuote(wvWinForms)})
)
if (${psQuote(appIconPath || "")} -and (Test-Path ${psQuote(appIconPath || "")})) {
  $argsList += ('/win32icon:' + ${psQuote(appIconPath || "")})
}
${csArgsPs}
& $csc @argsList
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
& $csc /nologo /target:exe /platform:x64 /optimize+ /warn:4 /warnaserror /r:System.Web.Extensions.dll ('/out:' + ${psQuote(tmpRelay)}) ${psQuote(RELAY_SOURCE)}
if ($LASTEXITCODE -ne 0) { throw "MCP relay compilation failed with exit code $LASTEXITCODE" }
`;

  await runPowerShell(compileScript, 60000);

  let swapped = false;
  try {
    fs.renameSync(tmpRelay, relay);
    fs.renameSync(tmpExePath, exePath);
    swapped = true;
  } catch {
    if (!fs.existsSync(exePath)) {
      throw new Error("Unable to place compiled DshWebDesk.exe");
    }
  }

  if (swapped) {
    try { fs.rmSync(tmpExePath, { force: true }); } catch {}
    fs.writeFileSync(
      path.join(runtimeDir, "build-meta.json"),
      JSON.stringify(
        {
          sourceHash: getSourceFingerprint(),
          builtAt: new Date().toISOString()
        },
        null,
        2
      ) + "\n",
      "utf8"
    );
    await flushWindowsIconCache();
  }

  return { rebuilt: swapped, pendingRestart: !swapped, exePath };
}

export async function getShortcutStatus() {
  if (process.platform !== "win32") {
    return { startMenu: false, startup: false, desktop: false };
  }

  const checks = Object.entries(SHORTCUT_FOLDERS).map(([key, dir]) =>
    `  ${key} = (Get-DshWebDeskLinks ([Environment]::GetFolderPath('${dir}')) $exe $wsh ${key === "startup" ? "$true" : "$false"}).Owned.Count -gt 0`
  );
  const script = `${shortcutScriptPrelude()}
@{
${checks.join("\n")}
} | ConvertTo-Json -Compress`;
  try {
    const { stdout } = await runPowerShell(script, 15000);
    const parsed = JSON.parse(stdout.trim());
    return {
      startMenu: Boolean(parsed.startMenu),
      startup: Boolean(parsed.startup),
      desktop: Boolean(parsed.desktop)
    };
  } catch {
    return { startMenu: false, startup: false, desktop: false };
  }
}

export async function setShortcut(target, enabled) {
  if (process.platform !== "win32") {
    throw new Error("Shortcuts are only supported on Windows.");
  }
  if (!Object.prototype.hasOwnProperty.call(SHORTCUT_FOLDERS, target)) {
    throw new Error(`Unknown shortcut target: ${target}`);
  }

  if (enabled) {
    await ensureTrayExecutable();
  }

  const exePath = getTrayExePath();
  const runtimeDir = getRuntimeDir();
  const iconPath = enabled ? ensureHarnessShortcutIcon(runtimeDir) : "";

  const folderName = SHORTCUT_FOLDERS[target];
  const args = target === "startup" ? "--startup" : "";
  const desc = "DeepSeek Harness";
  const aumidPatch = target === "startMenu"
    ? `
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPropStoreLnk {
    int GetCount(out uint cProps);
    int GetAt(uint iProp, out LnkPropKey pkey);
    int GetValue(ref LnkPropKey key, out LnkPropVar pv);
    int SetValue(ref LnkPropKey key, ref LnkPropVar pv);
    int Commit();
}
[ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPersistFileLnk {
    void GetClassID(out Guid pClassID);
    [PreserveSig] int IsDirty();
    void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
    void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
    void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
}
[ComImport, Guid("00021401-0000-0000-C000-000000000046")]
public class ShellLinkCom {}
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct LnkPropKey { public Guid fmtid; public uint pid; public LnkPropKey(Guid g, uint p) { fmtid = g; pid = p; } }
[StructLayout(LayoutKind.Explicit)]
public struct LnkPropVar : IDisposable {
    [FieldOffset(0)] public ushort vt;
    [FieldOffset(8)] public IntPtr ptr;
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref LnkPropVar pvar);
    public static LnkPropVar FromStr(string s) { return new LnkPropVar { vt = 31, ptr = Marshal.StringToCoTaskMemUni(s) }; }
    public static LnkPropVar FromGuid(Guid g) { IntPtr p = Marshal.AllocCoTaskMem(16); Marshal.Copy(g.ToByteArray(), 0, p, 16); return new LnkPropVar { vt = 72, ptr = p }; }
    public void Dispose() { PropVariantClear(ref this); }
}
public static class LnkAumidHelper {
    public static void Apply(string lnkPath, string aumid, string clsidStr) {
        var sl = new ShellLinkCom();
        var pf = (IPersistFileLnk)sl;
        pf.Load(lnkPath, 2);
        var ps = (IPropStoreLnk)sl;
        var pkId = new LnkPropKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
        var pkClsid = new LnkPropKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 26);
        using (var pv1 = LnkPropVar.FromStr(aumid)) { var v = pv1; ps.SetValue(ref pkId, ref v); }
        using (var pv2 = LnkPropVar.FromGuid(new Guid(clsidStr))) { var v = pv2; ps.SetValue(ref pkClsid, ref v); }
        ps.Commit();
        pf.Save(lnkPath, true);
    }
}
"@
[LnkAumidHelper]::Apply($lnk, ${psQuote(APP_AUMID)}, ${psQuote(TOAST_ACTIVATOR_CLSID)})
`
    : "";

  const lookup = `${shortcutScriptPrelude()}
$links = Get-DshWebDeskLinks ([Environment]::GetFolderPath('${folderName}')) $exe $wsh ${target === "startup" ? "$true" : "$false"}`;
  const script = enabled
    ? `${lookup}
$lnk = Get-DshWebDeskWritableLink $links
$sc = $wsh.CreateShortcut($lnk)
$sc.TargetPath = ${psQuote(exePath)}
$sc.WorkingDirectory = ${psQuote(runtimeDir)}
$sc.Arguments = ${psQuote(args)}
$sc.Description = ${psQuote(desc)}
$sc.IconLocation = (${psQuote(iconPath)} + ',0')
$sc.Save()
${aumidPatch}
Remove-DshWebDeskOwnedLinks $links $lnk
`
    : `${lookup}
Remove-DshWebDeskOwnedLinks $links $null
`;

  await runPowerShell(script, 20000);
  await flushWindowsIconCache();
  return await getShortcutStatus();
}

export async function launchTrayProcess(extraArgs = []) {
  const { exePath } = await ensureTrayExecutable();
  const child = spawn(exePath, extraArgs, {
    cwd: getRuntimeDir(),
    detached: true,
    stdio: "ignore",
    windowsHide: false
  });
  await new Promise((resolve, reject) => {
    child.once("error", reject);
    child.once("spawn", resolve);
  });
  child.unref();
  return { exePath, pid: child.pid };
}
