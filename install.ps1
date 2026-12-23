# Installs or updates RAMTree for the current user, without questions. No administrator rights needed.
#   irm https://raw.githubusercontent.com/brandonchanfennimore/RamTree/main/install.ps1 | iex
& {
    $ErrorActionPreference = 'Stop'
    $url = if ($env:RAMTREE_URL) { $env:RAMTREE_URL } else { 'https://github.com/brandonchanfennimore/RamTree/releases/latest/download/RAMTree-Setup.exe' }
    if (Get-Process RAMTree -ErrorAction SilentlyContinue) { throw 'RAMTree is running. Close it, then try again.' }

    Write-Host 'Downloading RAMTree...'
    $setup = "$env:TEMP\RAMTree-Setup.exe"
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    (New-Object Net.WebClient).DownloadFile($url, $setup)
    $open = if ($env:RAMTREE_NO_OPEN) { 0 } else { 1 }
    $p = Start-Process $setup "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /OPEN=$open" -PassThru
    $null = $p.Handle  # without this, the exit code is lost
    $p.WaitForExit()   # not -Wait, which would also wait for RAMTree itself to close
    Remove-Item $setup -ErrorAction SilentlyContinue
    if ($p.ExitCode) { throw "The setup failed (code $($p.ExitCode)). RAMTree needs 64-bit Windows 10 version 1903 or later." }
    Write-Host 'Installed. You can also open RAMTree from the Start menu.'
}
