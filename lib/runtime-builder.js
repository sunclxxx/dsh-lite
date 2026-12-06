import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { execFile, spawn } from "node:child_process";
import { fileURLToPath } from "node:url";
import { getRuntimeDir } from "./defaults.js";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ICON_GEN_VERSION = "v7-dsh-lite-slim-pixel";
const APP_AUMID = "DeepSeekHarness.Lite";
const TOAST_ACTIVATOR_CLSID = "{7E3E29F1-8F5D-4A28-9E15-9C6487D3A1B2}";
const PKG_ROOT = path.resolve(__dirname, "..");
const NATIVE_DIR = path.join(PKG_ROOT, "native");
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

const SHORTCUT_NAMES = {
  startMenu: "DeepSeek Harness.lnk",
  startup: "DeepSeek Harness.lnk",
  desktop: "DeepSeek Harness.lnk"
};
const LEGACY_STARTUP_SHORTCUT_NAMES = ["DeepSeek Harness (托盘自启).lnk"];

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
  return path.join(getRuntimeDir(), "DshLite.exe");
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

  // Generate crisp hand-crafted slim ("Lite") pixel-art whale icons natively with zero external image dependency:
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

# Hand-crafted slim ("Lite") pixel-art whale sprites aligned per native resolution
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
  for (const filePath of csFiles) {
    hash.update(path.basename(filePath));
    hash.update(fs.readFileSync(filePath));
  }
  if (fs.existsSync(SOURCE_ICO)) {
    hash.update(fs.readFileSync(SOURCE_ICO));
  }
  return hash.digest("hex").slice(0, 16);
}

export function getRuntimeStatus() {
  const runtimeDir = getRuntimeDir();
  const exePath = getTrayExePath();
  const metaPath = path.join(runtimeDir, "build-meta.json");
  const hasWebView2Dlls =
    fs.existsSync(path.join(runtimeDir, "Microsoft.Web.WebView2.Core.dll")) &&
    fs.existsSync(path.join(runtimeDir, "Microsoft.Web.WebView2.WinForms.dll")) &&
    fs.existsSync(path.join(runtimeDir, "WebView2Loader.dll"));

  let builtHash = "";
  try {
    if (fs.existsSync(metaPath)) {
      builtHash = JSON.parse(fs.readFileSync(metaPath, "utf8")).sourceHash || "";
    }
  } catch {
    builtHash = "";
  }

  const currentHash = getSourceFingerprint();
  const exeExists = fs.existsSync(exePath);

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

function tryCopyPreexistingWebView2Dlls(runtimeDir) {
  const candidates = [
    path.join(PKG_ROOT, "native")
  ];
  const files = [
    "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.WinForms.dll",
    "WebView2Loader.dll"
  ];
  for (const dir of candidates) {
    if (files.every((f) => fs.existsSync(path.join(dir, f)))) {
      for (const f of files) {
        const dest = path.join(runtimeDir, f);
        if (!fs.existsSync(dest)) {
          fs.copyFileSync(path.join(dir, f), dest);
        }
      }
      return true;
    }
  }
  return false;
}

async function ensureWebView2Dlls(runtimeDir) {
  const required = [
    "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.WinForms.dll",
    "WebView2Loader.dll"
  ];
  if (required.every((f) => fs.existsSync(path.join(runtimeDir, f)))) {
    return;
  }

  if (tryCopyPreexistingWebView2Dlls(runtimeDir)) {
    return;
  }

  const script = `
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$dir = ${psQuote(runtimeDir)}
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$index = Invoke-RestMethod -Uri 'https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/index.json' -TimeoutSec 20
$ver = $index.versions | Where-Object { $_ -notmatch '-' } | Select-Object -Last 1
$url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$ver/microsoft.web.webview2.$ver.nupkg"
$zip = Join-Path $dir '_wv2.zip'
$ext = Join-Path $dir '_wv2_extract'
Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing -TimeoutSec 45
if (Test-Path $ext) { Remove-Item $ext -Recurse -Force }
Expand-Archive -Path $zip -DestinationPath $ext -Force
Copy-Item (Join-Path $ext 'lib\\net462\\Microsoft.Web.WebView2.Core.dll') $dir -Force
Copy-Item (Join-Path $ext 'lib\\net462\\Microsoft.Web.WebView2.WinForms.dll') $dir -Force
Copy-Item (Join-Path $ext 'runtimes\\win-x64\\native\\WebView2Loader.dll') $dir -Force
Remove-Item $zip -Force -ErrorAction SilentlyContinue
Remove-Item $ext -Recurse -Force -ErrorAction SilentlyContinue
Write-Output $ver
`;
  await runPowerShell(script, 120000);
}

export async function ensureTrayExecutable({ force = false } = {}) {
  if (process.platform !== "win32") {
    throw new Error("DSH Lite native shell is currently only supported on Windows.");
  }
  const csFiles = getNativeSourceFiles();
  if (csFiles.length === 0) {
    throw new Error(`Missing native C# source files in: ${NATIVE_DIR}`);
  }

  const runtimeDir = getRuntimeDir();
  fs.mkdirSync(runtimeDir, { recursive: true });

  const appIconPath = await ensureOfficialAppIcon(runtimeDir);
  await ensureWebView2Dlls(runtimeDir);

  const status = getRuntimeStatus();
  const exePath = getTrayExePath();
  const tmpExePath = path.join(runtimeDir, "DshLite.new.exe");
  if (!force && status.exeReady && !status.needsRebuild) {
    try { fs.rmSync(tmpExePath, { force: true }); } catch {}
    return { rebuilt: false, exePath: status.exePath };
  }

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
`;

  await runPowerShell(compileScript, 60000);

  let swapped = false;
  try {
    fs.renameSync(tmpExePath, exePath);
    swapped = true;
  } catch {
    if (!fs.existsSync(exePath)) {
      throw new Error("Unable to place compiled DshLite.exe");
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

  const legacyStartupChecks = LEGACY_STARTUP_SHORTCUT_NAMES.map(
    (name) => `(Test-Path (Join-Path ([Environment]::GetFolderPath('Startup')) ${psQuote(name)}))`
  ).join(" -or ");
  const script = `
$res = @{
  startMenu = Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) ${psQuote(SHORTCUT_NAMES.startMenu)})
  startup   = (Test-Path (Join-Path ([Environment]::GetFolderPath('Startup')) ${psQuote(SHORTCUT_NAMES.startup)}))${legacyStartupChecks ? ` -or ${legacyStartupChecks}` : ""}
  desktop   = Test-Path (Join-Path ([Environment]::GetFolderPath('Desktop')) ${psQuote(SHORTCUT_NAMES.desktop)})
}
$res | ConvertTo-Json -Compress
`;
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
  if (!Object.prototype.hasOwnProperty.call(SHORTCUT_NAMES, target)) {
    throw new Error(`Unknown shortcut target: ${target}`);
  }

  if (enabled) {
    await ensureTrayExecutable();
  }

  const exePath = getTrayExePath();
  const runtimeDir = getRuntimeDir();
  const appIconPath = path.join(runtimeDir, "app.ico");
  const iconPath = fs.existsSync(appIconPath) ? appIconPath : exePath;

  const folderName = target === "startMenu" ? "Programs" : target === "startup" ? "Startup" : "Desktop";
  const lnkName = SHORTCUT_NAMES[target];
  const args = target === "startup" ? "--startup" : "";
  const desc =
    target === "startup"
      ? "登录 Windows 后自动启动 DeepSeek Harness"
      : "DeepSeek Harness（轻量托盘版）";
  const legacyStartupCleanup =
    target === "startup"
      ? LEGACY_STARTUP_SHORTCUT_NAMES.map(
          (name) =>
            `$legacyLnk = Join-Path ([Environment]::GetFolderPath('Startup')) ${psQuote(name)}; if (Test-Path $legacyLnk) { Remove-Item $legacyLnk -Force }`
        ).join("\n")
      : "";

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

  const script = enabled
    ? `
$ErrorActionPreference = 'Stop'
$lnk = Join-Path ([Environment]::GetFolderPath(${psQuote(folderName)})) ${psQuote(lnkName)}
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($lnk)
$sc.TargetPath = ${psQuote(exePath)}
$sc.WorkingDirectory = ${psQuote(runtimeDir)}
$sc.Arguments = ${psQuote(args)}
$sc.Description = ${psQuote(desc)}
$sc.IconLocation = (${psQuote(iconPath)} + ',0')
$sc.Save()
${aumidPatch}
${legacyStartupCleanup}
`
    : `
$lnk = Join-Path ([Environment]::GetFolderPath(${psQuote(folderName)})) ${psQuote(lnkName)}
if (Test-Path $lnk) { Remove-Item $lnk -Force }
${legacyStartupCleanup}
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
  child.unref();
  return { exePath, pid: child.pid };
}
