# Installs or updates RAMTree for the current user. No administrator rights needed.
#   irm https://raw.githubusercontent.com/brandonchanfennimore/RamTree/main/install.ps1 | iex
& {
    $ErrorActionPreference = 'Stop'
    $url = if ($env:RAMTREE_URL) { $env:RAMTREE_URL } else { 'https://github.com/brandonchanfennimore/RamTree/releases/latest/download/RAMTree.exe' }
    $dir = "$env:LOCALAPPDATA\Programs\RAMTree"
    $exe = "$dir\RAMTree.exe"

    if (-not [Environment]::Is64BitOperatingSystem) { throw 'RAMTree needs 64-bit Windows.' }
    $net = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue
    if (-not $net -or $net.Release -lt 528040) { throw 'RAMTree needs .NET Framework 4.8. Run Windows Update, then try again.' }
    if (Get-Process RAMTree -ErrorAction SilentlyContinue) { throw 'RAMTree is running. Close it, then try again.' }

    Write-Host 'Downloading RAMTree...'
    New-Item -ItemType Directory -Force $dir | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    # Download beside the old copy first, so a failed download cannot break it.
    try {
        (New-Object Net.WebClient).DownloadFile($url, "$exe.new")
        Move-Item -Force "$exe.new" $exe
    } finally { Remove-Item "$exe.new" -ErrorAction SilentlyContinue }

    $link = (New-Object -ComObject WScript.Shell).CreateShortcut("$([Environment]::GetFolderPath('Programs'))\RAMTree.lnk")
    $link.TargetPath = $exe
    $link.Save()
    Write-Host "Installed $exe. You can also open RAMTree from the Start menu."
    if (-not $env:RAMTREE_NO_OPEN) { Start-Process $exe }
}
