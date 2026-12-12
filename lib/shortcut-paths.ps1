function Get-DshWebDeskLinks($folder, $exe, $shell, [bool]$startup) {
    $names = @('DSH WebDesk.lnk', 'DSH Desk.lnk', 'DeepSeek Harness.lnk', 'DeepSeek Harness Lite.lnk')
    $runtime = [IO.Path]::GetDirectoryName($exe)
    $targets = @($exe)
    if ([IO.Path]::GetFileName($runtime) -ieq 'dsh-webdesk') {
        $targets += Join-Path ([IO.Path]::GetDirectoryName($runtime)) 'dsh-desk\DshDesk.exe'
        $targets += Join-Path ([IO.Path]::GetDirectoryName($runtime)) 'dsh-lite\DshLite.exe'
    }
    if ($startup) { $names += 'DeepSeek Harness (托盘自启).lnk' }
    $owned = @(foreach ($name in $names) {
        if (!$folder) { break }
        $path = Join-Path $folder $name
        if (![IO.File]::Exists($path)) { continue }
        try {
            $target = $shell.CreateShortcut($path).TargetPath
            if ($target -and ($targets -icontains [IO.Path]::GetFullPath($target))) { $path }
        } catch {
            # Keep unreadable or unrelated shortcuts in place.
        }
    })
    $preferred = if ($folder) { Join-Path $folder $names[0] }
    [pscustomobject]@{ Preferred = $preferred; Owned = $owned }
}

function Get-DshWebDeskWritableLink($links) {
    if (!$links.Preferred) { throw 'Windows shortcut folder is unavailable.' }
    if ((Test-Path -LiteralPath $links.Preferred) -and $links.Owned -notcontains $links.Preferred) {
        if ($links.Owned.Count) { return $links.Owned[0] }
        throw "Shortcut already in use: $($links.Preferred)"
    }
    return $links.Preferred
}

function Remove-DshWebDeskOwnedLinks($links, $keep) {
    foreach ($path in $links.Owned) {
        if ($path -ne $keep) { Remove-Item -LiteralPath $path -Force }
    }
}
