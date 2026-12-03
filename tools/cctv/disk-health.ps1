<#
  TMOS - Module CCTV (Prompt 103) - kesehatan disk server rekaman.

  HANYA MEMBACA: Get-PhysicalDisk, Get-StorageReliabilityCounter, Get-Partition.
  Tidak memasang aplikasi, tidak mengubah setting disk / RAID / BitLocker.
  Menulis SATU file JSON (default C:\ProgramData\Terakarsa\cctv\disk-health.json) yang dibaca
  API TMOS (Cctv:DiskHealthFile). Nilai yang tidak tersedia ditulis null; script tidak boleh gagal.

  Get-StorageReliabilityCounter (suhu, jam nyala, error) butuh hak admin -> dijalankan Task Scheduler
  sebagai SYSTEM tiap 15 menit. Pendaftaran (PowerShell sebagai Administrator, sesuaikan lokasi script):

    $a = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "C:\TMOS\tools\cctv\disk-health.ps1"'
    $t = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 15)
    $s = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -StartWhenAvailable
    Register-ScheduledTask -TaskName 'TMOS CCTV disk health' -Action $a -Trigger $t -Settings $s -User 'SYSTEM' -RunLevel Highest -Force

  Format file:
    { "generatedAt": "2026-12-01T15:00:00.000+07:00", "computer": "TKA001",
      "disks": [ { "number": 1, "model": "...", "serialLast4": "AB12", "mediaType": "HDD", "busType": "SATA",
                   "sizeBytes": 3000592982016, "healthStatus": "Healthy", "operationalStatus": "OK",
                   "temperatureC": 36, "powerOnHours": 1234, "readErrors": 0, "writeErrors": 0,
                   "driveLetters": ["G"] } ] }
#>

param(
    [string]$OutFile = 'C:\ProgramData\Terakarsa\cctv\disk-health.json'
)

$ErrorActionPreference = 'SilentlyContinue'

function Get-Val($obj, [string]$name) {
    try {
        if ($null -eq $obj) { return $null }
        $v = $obj.$name
        if ($null -eq $v) { return $null }
        return $v
    } catch { return $null }
}

function To-Long($v) {
    try { if ($null -eq $v -or "$v" -eq '') { return $null }; return [long]$v } catch { return $null }
}

function To-Text($v) {
    try {
        if ($null -eq $v) { return $null }
        if ($v -is [System.Array]) { $v = ($v | ForEach-Object { "$_" }) -join ', ' }
        $s = "$v".Trim()
        if ($s -eq '') { return $null }
        return $s
    } catch { return $null }
}

$disks = @()
try { $physical = @(Get-PhysicalDisk -ErrorAction SilentlyContinue) } catch { $physical = @() }

foreach ($pd in $physical) {
    $number = $null
    try { $number = [int](Get-Val $pd 'DeviceId') } catch { $number = $null }

    $serial = To-Text (Get-Val $pd 'SerialNumber')
    $serialLast4 = $null
    if ($serial) { $serial = $serial.Trim().TrimEnd('.').Trim(); $serialLast4 = if ($serial.Length -gt 4) { $serial.Substring($serial.Length - 4) } else { $serial } }

    $rel = $null
    try { $rel = $pd | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue } catch { $rel = $null }

    $temp = To-Long (Get-Val $rel 'Temperature')
    if ($temp -eq 0) { $temp = $null }   # 0 = tidak dilaporkan

    $letters = @()
    if ($null -ne $number) {
        try {
            $letters = @(Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue |
                Where-Object { $_.DriveLetter -and "$($_.DriveLetter)".Trim() -ne '' -and [int][char]$_.DriveLetter -ne 0 } |
                ForEach-Object { "$($_.DriveLetter)".ToUpper() })
        } catch { $letters = @() }
    }

    $disks += [ordered]@{
        number            = $number
        model             = To-Text (Get-Val $pd 'FriendlyName')
        serialLast4       = $serialLast4
        mediaType         = To-Text (Get-Val $pd 'MediaType')
        busType           = To-Text (Get-Val $pd 'BusType')
        sizeBytes         = To-Long (Get-Val $pd 'Size')
        healthStatus      = To-Text (Get-Val $pd 'HealthStatus')
        operationalStatus = To-Text (Get-Val $pd 'OperationalStatus')
        temperatureC      = $temp
        powerOnHours      = To-Long (Get-Val $rel 'PowerOnHours')
        readErrors        = To-Long (Get-Val $rel 'ReadErrorsTotal')
        writeErrors       = To-Long (Get-Val $rel 'WriteErrorsTotal')
        driveLetters      = @($letters)
    }
}

$hasil = [ordered]@{
    generatedAt = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss.fffzzz')
    computer    = $env:COMPUTERNAME
    disks       = @($disks)
}

try {
    $dir = Split-Path -Parent $OutFile
    if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $json = ConvertTo-Json -InputObject $hasil -Depth 5
    # Tulis ke file sementara lalu ganti -> API tidak pernah membaca file setengah jadi. UTF-8 tanpa BOM.
    $tmp = "$OutFile.tmp"
    [System.IO.File]::WriteAllText($tmp, $json, (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -Path $tmp -Destination $OutFile -Force
} catch {
    # Script tidak boleh gagal: file lama dibiarkan (API menandainya "sudah lama" setelah 1 jam).
}
exit 0
