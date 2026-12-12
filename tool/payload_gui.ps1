<#
  GitHub 工具箱（合并版）
  ------------------------------------------------------------
  1) 加速 GitHub：只给 GitHub 相关域名写死一个实测最快的 IP（改 hosts，不动别的网站）
  2) 系统代理开关：一键开 / 一键关，自动找本机代理客户端占用的端口

  Action：menu（默认，菜单）/ accel / restore / on / off / toggle / status
  其它：-Port 指定代理端口，-DryRun 只看不做
#>
param(
  [ValidateSet('menu', 'accel', 'restore', 'on', 'off', 'toggle', 'status')]
  [string]$Action = 'menu',
  [int]$Port = 0,
  [switch]$DryRun,
  [switch]$NoPause,
  [int]$TimeoutMs = 700
)

$ErrorActionPreference = 'Continue'

$Tag     = '# gh-accel'
$MarkerA = '# ==== GitHub Accel BEGIN ===='
$MarkerB = '# ==== GitHub Accel END ===='

$isWindowsHost = ($env:OS -eq 'Windows_NT')
$HostsPath = if ($DryRun) { Join-Path $PSScriptRoot 'hosts-test.txt' } else { Join-Path $env:SystemRoot 'System32\drivers\etc\hosts' }
$RegPath   = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$BackupDir = if ($env:APPDATA) { Join-Path $env:APPDATA 'github-toolbox' } else { Join-Path $PSScriptRoot 'backup' }
$BackupFile = Join-Path $BackupDir 'proxy-backup.json'

# ---------------------------------------------------------------- GitHub 候选 IP
$githubPool = @('20.205.243.166','140.82.112.3','140.82.113.4','140.82.114.3','4.237.22.38','20.27.177.113','20.200.245.247','20.26.156.215','20.207.73.82')
$apiPool    = @('20.205.243.168','140.82.112.5','140.82.113.5','4.237.22.34','20.27.177.116','20.200.245.245','20.26.156.210')
$assetPool  = @('185.199.108.215','185.199.109.215','185.199.110.215','185.199.111.215')
$rawPool    = @('185.199.108.133','185.199.109.133','185.199.110.133','185.199.111.133')
$codePool   = @('20.205.243.165','140.82.112.9','140.82.113.9','4.237.22.39')

$targets = [ordered]@{
  'github.com'                          = $githubPool
  'www.github.com'                      = $githubPool
  'api.github.com'                       = $apiPool
  'github.githubassets.com'              = $assetPool
  'raw.githubusercontent.com'            = $rawPool
  'avatars.githubusercontent.com'        = $rawPool
  'objects.githubusercontent.com'        = $rawPool
  'gist.githubusercontent.com'           = $rawPool
  'gist.github.com'                      = $codePool
  'camo.githubusercontent.com'           = $rawPool
  'user-images.githubusercontent.com'     = $rawPool
  'media.githubusercontent.com'          = $rawPool
  'private-user-images.githubusercontent.com' = $rawPool
  'codeload.github.com'                  = $codePool
}

# 常见代理客户端的本地端口（只认 HTTP 代理：Clash / Clash Verge / v2rayN 等）
$portCandidates = @(7890, 7897, 7891, 10809, 10801, 2080, 8889, 4780)

# ---------------------------------------------------------------- 通用
function Test-Admin {
  if (-not $isWindowsHost) { return $true }
  $id = [Security.Principal.WindowsIdentity]::GetCurrent()
  (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-Tcp {
  param([string]$IP, [int]$Port = 443, [int]$Wait = -1)
  if ($Wait -lt 0) { $Wait = $TimeoutMs }
  $client = New-Object System.Net.Sockets.TcpClient
  try {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $async = $client.BeginConnect($IP, $Port, $null, $null)
    if (-not $async.AsyncWaitHandle.WaitOne($Wait, $false)) { return -1 }
    $client.EndConnect($async)
    $watch.Stop()
    return [int]$watch.ElapsedMilliseconds
  } catch {
    return -1
  } finally {
    try { $client.Close() } catch { }
  }
}

function Test-Tls {
  param([string]$IP, [string]$HostName, [int]$Wait = 2600)
  $client = New-Object System.Net.Sockets.TcpClient
  try {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $ar = $client.BeginConnect($IP, 443, $null, $null)
    if (-not $ar.AsyncWaitHandle.WaitOne($Wait, $false)) { return -1 }
    $client.EndConnect($ar)
    $stream = $client.GetStream()
    $ssl = New-Object System.Net.Security.SslStream($stream, $false, { param($a,$b,$c,$d) return $true })
    $cb = [System.AsyncCallback]{ param($x) try { $x.AsyncState.EndAuthenticateAsClient($x) } catch { } }
    $a2 = $ssl.BeginAuthenticateAsClient($HostName, $cb, $null)
    if (-not $a2.AsyncWaitHandle.WaitOne($Wait, $false)) { return -1 }
    if (-not $ssl.IsAuthenticated) { return -1 }
    try { $ssl.WriteTimeout = 800 } catch { }
    $req = [Text.Encoding]::ASCII.GetBytes("HEAD / HTTP/1.1`r`nHost: $HostName`r`nUser-Agent: GitHubToolbox`r`nConnection: close`r`n`r`n")
    $ssl.Write($req, 0, $req.Length)
    $buf = New-Object byte[] 64
    $n = 0
    try { $ssl.ReadTimeout = 800; $n = $ssl.Read($buf, 0, $buf.Length) } catch { }
    $watch.Stop()
    if ($n -le 0) { return -1 }
    $line = [Text.Encoding]::ASCII.GetString($buf, 0, $n)
    if ($line -notmatch 'HTTP/1\.') { return -1 }
    return [int]$watch.ElapsedMilliseconds
  } catch {
    return -1
  } finally {
    try { $client.Close() } catch { }
  }
}

function Start-Elevated {
  param([string]$Act)
  $argList = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -Action {1}' -f $PSCommandPath, $Act
  try {
    Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs | Out-Null
    return $true
  } catch {
    return $false
  }
}

# ---------------------------------------------------------------- hosts
function Read-HostsLines {
  if (Test-Path -LiteralPath $HostsPath) { return @(Get-Content -LiteralPath $HostsPath -Encoding UTF8) }
  return @()
}

function Write-HostsLines {
  param([string[]]$Lines)
  $enc = New-Object System.Text.UTF8Encoding($false)
  [System.IO.File]::WriteAllLines($HostsPath, $Lines, $enc)
}

function Remove-ManagedLines {
  param([string[]]$Lines)
  $out = New-Object System.Collections.Generic.List[string]
  foreach ($line in $Lines) {
    if ($line -like "*$Tag*") { continue }
    if ($line.Trim() -eq $MarkerA -or $line.Trim() -eq $MarkerB) { continue }
    $out.Add($line)
  }
  return $out.ToArray()
}

function Invoke-Restore {
  $lines = Read-HostsLines
  $clean = Remove-ManagedLines $lines
  Write-HostsLines $clean
  if (-not $DryRun -and $isWindowsHost) { & ipconfig /flushdns | Out-Null }
  Write-Host ''
  Write-Host '  已还原：GitHub 相关条目全部删除，其它网站没动。' -ForegroundColor Green
  if (-not $DryRun) { Write-Host '  浏览器可能还要关掉重开一次。' -ForegroundColor DarkGray }
}

# ---------------------------------------------------------------- 动态 IP（DoH，快速版）
# 只查 6 个代表域名，其余域名复用同组结果；首选国内可达的阿里 / 腾讯 DoH，
# 每家连续失败 2 次就整轮跳过，避免把时间耗在超时上。
$script:DohCache = @{}
$script:DohFail = @{}
$dohRep = @{
  'www.github.com' = 'github.com'
  'avatars.githubusercontent.com' = 'raw.githubusercontent.com'
  'objects.githubusercontent.com' = 'raw.githubusercontent.com'
  'gist.githubusercontent.com' = 'raw.githubusercontent.com'
  'camo.githubusercontent.com' = 'raw.githubusercontent.com'
  'user-images.githubusercontent.com' = 'raw.githubusercontent.com'
  'media.githubusercontent.com' = 'raw.githubusercontent.com'
  'private-user-images.githubusercontent.com' = 'raw.githubusercontent.com'
}

function Get-DohIPs {
  param([string]$Domain)
  if ($script:DohCache.ContainsKey($Domain)) { return ,$script:DohCache[$Domain] }
  try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }
  $providers = @(
    @{ k = 'ali';     u = ('https://dns.alidns.com/resolve?name={0}&type=A' -f $Domain); h = @{} },
    @{ k = 'tencent'; u = ('https://doh.pub/dns-query?name={0}&type=A' -f $Domain);        h = @{ accept = 'application/dns-json' } },
    @{ k = 'cf';      u = ('https://1.1.1.1/dns-query?name={0}&type=A' -f $Domain);        h = @{ accept = 'application/dns-json' } }
  )
  foreach ($p in $providers) {
    if ($script:DohFail[$p.k] -ge 2) { continue }
    try {
      $r = Invoke-RestMethod -Uri $p.u -Headers $p.h -TimeoutSec 2
      $ips = @()
      if ($r.Answer) {
        foreach ($a in @($r.Answer)) {
          if (("$($a.type)" -eq '1' -or "$($a.type)" -eq 'A') -and $a.data) { $ips += [string]$a.data }
        }
      }
      if ($ips.Count -gt 0) { $script:DohCache[$Domain] = $ips; return ,$ips }
      $script:DohFail[$p.k] = 1 + [int]$script:DohFail[$p.k]
    } catch {
      $script:DohFail[$p.k] = 1 + [int]$script:DohFail[$p.k]
    }
  }
  $script:DohCache[$Domain] = @()
  return ,@()
}

function Invoke-Apply {
  $lines = Read-HostsLines
  $clean = Remove-ManagedLines $lines

  Write-Host ''
  Write-Host '  ① 解析现网 IP（只查 6 个代表域名）……' -ForegroundColor DarkGray
  $repCache = @{}
  foreach ($rep in @('github.com','api.github.com','github.githubassets.com','raw.githubusercontent.com','gist.github.com','codeload.github.com')) {
    $ips = @(Get-DohIPs -Domain $rep)
    $repCache[$rep] = $ips
    if ($ips.Count -gt 0) { Write-Host ('  DNS {0,-30} 现网 {1} 个：{2}' -f $rep, $ips.Count, ($ips -join ', ')) -ForegroundColor DarkGray }
    else { Write-Host ('  DNS {0,-30} 没拿到（用内置 IP 兜底）' -f $rep) -ForegroundColor Yellow }
  }
  $pool = @{}
  foreach ($domain in $targets.Keys) {
    $rep = $domain
    if ($dohRep.ContainsKey($domain)) { $rep = $dohRep[$domain] }
    $dyn = @()
    if ($repCache.ContainsKey($rep)) { $dyn = $repCache[$rep] }
    $list = @()
    foreach ($ip in @($dyn | Select-Object -First 3)) { if ($list -notcontains $ip) { $list += $ip } }
    foreach ($ip in @($targets[$domain])) { if ($list.Count -ge 6) { break }; if ($list -notcontains $ip) { $list += $ip } }
    $pool[$domain] = $list
  }
  Write-Host '  ② 测速（每个候选 0.7 秒，失败即跳过）……' -ForegroundColor DarkGray
  $chosen = [ordered]@{}
  $ipCache = @{}
  foreach ($domain in $targets.Keys) {
    $cand = @()
    foreach ($ip in $pool[$domain]) {
      if ($ipCache.ContainsKey($ip)) { $ms = $ipCache[$ip] }
      else { $ms = Test-Tcp -IP $ip; $ipCache[$ip] = $ms }
      if ($ms -ge 0) { $cand += @{ ip = $ip; ms = $ms } }
    }
    $cand = $cand | Sort-Object { $_.ms } | Select-Object -First 2
    $pick = $null
    foreach ($c in $cand) {
      $tls = Test-Tls -IP $c.ip -HostName $domain
      if ($tls -ge 0) { $pick = @{ ip = $c.ip; ms = $tls }; break }
    }
    if ($pick) {
      $chosen[$domain] = $pick
      Write-Host ('  {0,-34} -> {1,-16} {2} ms' -f $domain, $pick.ip, $pick.ms) -ForegroundColor Gray
    } else {
      Write-Host ('  {0,-34} -> 连不通或不支持 TLS，跳过' -f $domain) -ForegroundColor Yellow
    }
  }

  if ($chosen.Count -eq 0) {
    $fb = [ordered]@{}
    foreach ($domain in $targets.Keys) {
      $best = $null
      foreach ($ip in $pool[$domain]) {
        if (-not $ipCache.ContainsKey($ip)) { $ipCache[$ip] = Test-Tcp -IP $ip }
        $ms = $ipCache[$ip]
        if ($ms -lt 0) { continue }
        if ($null -eq $best -or $ms -lt $best.ms) { $best = @{ ip = $ip; ms = $ms } }
      }
      if ($best) { $fb[$domain] = $best }
    }
    if ($fb.Count -gt 0) {
      Write-Host ''
      Write-Host '  没有任何域名通过 TLS 校验（多为 SNI 被重置，或线路慢到 2.6 秒还没握手完）。' -ForegroundColor Yellow
      Write-Host ('  改用旧策略：能 TCP 连上就写。先写入 {0} 条，再复核一次。' -f $fb.Count) -ForegroundColor Yellow
      $chosen = $fb
    } else {
      Write-Host ''
      Write-Host '  一个 IP 都连不上：这条网络对 GitHub 封锁较彻底，hosts 方案无效。' -ForegroundColor Red
      Write-Host '  可以改用代理：菜单里选「开本地代理」，填你代理软件的端口。' -ForegroundColor Yellow
      return
    }
  }

  $block = New-Object System.Collections.Generic.List[string]
  $block.Add($MarkerA)
  $block.Add("$Tag generated " + (Get-Date -Format 'yyyy-MM-dd HH:mm'))
  foreach ($domain in $chosen.Keys) {
    $block.Add(('{0} {1} {2}' -f $chosen[$domain].ip, $domain, $Tag))
  }
  $block.Add($MarkerB)

  if (-not $DryRun) {
    $bak = Join-Path $env:TEMP ('hosts.bak.' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    Copy-Item -LiteralPath $HostsPath -Destination $bak -Force
    Write-Host ''
    Write-Host "  已备份原 hosts 到：$bak" -ForegroundColor DarkGray
  }

  $merged = New-Object System.Collections.Generic.List[string]
  foreach ($l in $clean) { $merged.Add($l) }
  if ($merged.Count -gt 0 -and $merged[$merged.Count - 1].Trim() -ne '') { $merged.Add('') }
  foreach ($l in $block) { $merged.Add($l) }

  Write-HostsLines $merged.ToArray()

  if (-not $DryRun -and $isWindowsHost) {
    & ipconfig /flushdns | Out-Null
    Start-Sleep -Milliseconds 300
  }

  Write-Host ''
  Write-Host ('  已写入 {0} 条 GitHub 域名。' -f $chosen.Count) -ForegroundColor Green
  if (-not $DryRun -and $isWindowsHost) {
    $ok = 0
    foreach ($domain in $chosen.Keys) {
      try {
        $addrs = [System.Net.Dns]::GetHostAddresses($domain) | ForEach-Object { $_.IPAddressToString }
        if ($addrs -contains $chosen[$domain].ip) { $ok++ }
        else { Write-Host ('  {0} 解析结果异常：{1}' -f $domain, ($addrs -join ', ')) -ForegroundColor Yellow }
      } catch { }
    }
    Write-Host ('  解析校验：{0}/{1} 指向新 IP' -f $ok, $chosen.Count) -ForegroundColor Gray
  }
  if (-not $DryRun -and $isWindowsHost) {
    Write-Host ''
    Write-Host '  连通性复核：实际请求 https://github.com/ ……' -ForegroundColor DarkGray
    $probe = $null
    try {
      [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
      $probe = Invoke-WebRequest -Uri 'https://github.com/' -Method Head -TimeoutSec 30 -UseBasicParsing -ErrorAction Stop
    } catch { $probe = $null }
    if ($null -ne $probe) {
      Write-Host ('  复核通过：HTTP {0}，GitHub 现在可以打开。' -f [int]$probe.StatusCode) -ForegroundColor Green
    } else {
      Write-Host '  复核没通过：换一个备用 IP 再写一次 hosts ……' -ForegroundColor Yellow
      $ok2 = $false
      foreach ($ip in $githubPool) {
        if ($ip -eq $chosen['github.com'].ip) { continue }
        if ((Test-Tls -IP $ip -HostName 'github.com') -lt 0) { continue }
        $block2 = New-Object System.Collections.Generic.List[string]
        $block2.Add($MarkerA)
        $block2.Add("$Tag generated " + (Get-Date -Format 'yyyy-MM-dd HH:mm'))
        foreach ($d in $chosen.Keys) {
          if ($d -eq 'github.com' -or $d -eq 'www.github.com') { $block2.Add(('{0} {1} {2}' -f $ip, $d, $Tag)) }
          else { $block2.Add(('{0} {1} {2}' -f $chosen[$d].ip, $d, $Tag)) }
        }
        $block2.Add($MarkerB)
        $m2 = New-Object System.Collections.Generic.List[string]
        foreach ($l in $clean) { $m2.Add($l) }
        if ($m2.Count -gt 0 -and $m2[$m2.Count - 1].Trim() -ne '') { $m2.Add('') }
        foreach ($l in $block2) { $m2.Add($l) }
        Write-HostsLines $m2.ToArray()
        & ipconfig /flushdns | Out-Null
        Start-Sleep -Milliseconds 400
        try { Invoke-WebRequest -Uri 'https://github.com/' -Method Head -TimeoutSec 30 -UseBasicParsing -ErrorAction Stop | Out-Null; $ok2 = $true } catch { $ok2 = $false }
        if ($ok2) { Write-Host ("  已切到备用 IP：$ip" ) -ForegroundColor Green; break }
      }
      if (-not $ok2) { Write-Host '  备用 IP 也不行：这条线路可能整段被拦，建议改用下载代理线路。' -ForegroundColor Red }
    }
  }

  Write-Host ''
  Write-Host '  关掉所有 Chrome 标签页重开（Chrome 自带 DNS 缓存），访问 github.com 试试。' -ForegroundColor Cyan
}

# ---------------------------------------------------------------- 系统代理
function Get-ProxyState {
  $s = @{ Enable = 0; Server = ''; Override = ''; Pac = '' }
  if (-not $isWindowsHost) { return $s }
  try {
    $item = Get-ItemProperty -LiteralPath $RegPath -ErrorAction Stop
    if ($null -ne $item.ProxyEnable) { $s.Enable = [int]$item.ProxyEnable }
    if ($null -ne $item.ProxyServer) { $s.Server = [string]$item.ProxyServer }
    if ($null -ne $item.ProxyOverride) { $s.Override = [string]$item.ProxyOverride }
    if ($null -ne $item.AutoConfigURL) { $s.Pac = [string]$item.AutoConfigURL }
  } catch { }
  return $s
}

function Update-ProxySettings {
  if ($DryRun -or -not $isWindowsHost) {
    Write-Host '  [试跑] 跳过刷新系统代理' -ForegroundColor DarkGray
    return
  }
  try {
    if (-not ('GhToolbox.WinInet' -as [type])) {
      Add-Type -Namespace GhToolbox -Name WinInet -MemberDefinition @'
[DllImport("wininet.dll", SetLastError=true, CharSet=CharSet.Auto)]
public static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
'@
    }
    [void][GhToolbox.WinInet]::InternetSetOption([IntPtr]::Zero, 39, [IntPtr]::Zero, 0)
    [void][GhToolbox.WinInet]::InternetSetOption([IntPtr]::Zero, 37, [IntPtr]::Zero, 0)
  } catch {
    Write-Host '  刷新系统代理失败（一般不影响，重启浏览器即可生效）' -ForegroundColor DarkYellow
  }
}

function Save-ProxyBackup {
  param($State)
  if ($DryRun) { return }
  try {
    if (-not (Test-Path -LiteralPath $BackupFile)) {
      if (-not (Test-Path -LiteralPath $BackupDir)) { New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null }
      $State | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $BackupFile -Encoding UTF8
    }
  } catch { }
}

function Find-ProxyPorts {
  $found = @()
  foreach ($p in $portCandidates) {
    if ((Test-Tcp -IP '127.0.0.1' -Port $p -Wait 250) -ge 0) { $found += $p }
  }
  return $found
}

function Invoke-ProxyOn {
  param([int]$FixedPort = 0)
  $state = Get-ProxyState
  $ports = @()
  if ($FixedPort -gt 0) { $ports = @($FixedPort) } else { $ports = Find-ProxyPorts }

  if ($ports.Count -eq 0) {
    Write-Host ''
    Write-Host '  没发现本机代理在监听。' -ForegroundColor Yellow
    Write-Host '  常见端口 7890 / 7897 / 10809 都没开——先把你自己的代理客户端启动起来，再点这一项。' -ForegroundColor Gray
    Write-Host '  客户端用的是别的端口？命令行版可指定：RUN.bat on -Port 你的端口' -ForegroundColor DarkGray
    return
  }

  $server = '127.0.0.1:' + $ports[0]
  if ($ports.Count -gt 1) {
    Write-Host ''
    Write-Host ('  发现多个可用端口：{0}，先用第一个 {1}' -f ($ports -join ' / '), $ports[0]) -ForegroundColor DarkGray
  }

  Save-ProxyBackup $state

  Write-Host ''
  Write-Host ('  检测到代理：{0}' -f $server) -ForegroundColor Gray
  if (-not $DryRun -and $isWindowsHost) {
    Set-ItemProperty -LiteralPath $RegPath -Name 'ProxyEnable' -Value 1 -Type DWord
    Set-ItemProperty -LiteralPath $RegPath -Name 'ProxyServer' -Value $server -Type String
    $ov = if ($state.Override) { $state.Override } else { '<local>;127.0.0.1;localhost' }
    Set-ItemProperty -LiteralPath $RegPath -Name 'ProxyOverride' -Value $ov -Type String
  } else {
    Write-Host ('  [试跑] 会写入 ProxyEnable=1，ProxyServer={0}' -f $server) -ForegroundColor DarkGray
  }
  Update-ProxySettings

  Write-Host '  系统代理已开启（全机生效，不只是 GitHub）。' -ForegroundColor Green
  if ($state.Pac -and -not $DryRun) {
    Write-Host '  注意：系统里还有「自动配置脚本（PAC）」，它会优先于手动代理，可能让你的代理设置不生效。' -ForegroundColor Yellow
  }
  Write-Host '  浏览器里的旧连接要重开标签页才走代理。' -ForegroundColor DarkGray
}

function Invoke-ProxyOff {
  $state = Get-ProxyState
  if (-not $DryRun -and $isWindowsHost) {
    Set-ItemProperty -LiteralPath $RegPath -Name 'ProxyEnable' -Value 0 -Type DWord
  } else {
    Write-Host '  [试跑] 会写入 ProxyEnable=0' -ForegroundColor DarkGray
  }
  Update-ProxySettings
  Write-Host ''
  Write-Host '  系统代理已关闭，恢复直连。' -ForegroundColor Green
  if ($state.Server) { Write-Host ('  （上次的代理地址还留着：{0}，下次开代理直接复用）' -f $state.Server) -ForegroundColor DarkGray }
}

function Show-Status {
  $state = Get-ProxyState
  Write-Host ''
  if ($state.Enable -eq 1) {
    $p = 0
    if ($state.Server -match '(\d+)$') { $p = [int]$Matches[1] }
    $alive = if ($p -gt 0) { Test-Tcp -IP '127.0.0.1' -Port $p -Wait 250 } else { -1 }
    $tail = if ($alive -ge 0) { '端口在监听，正常' } else { '端口没在监听——代理客户端没开' }
    Write-Host ('  代理：已开启 → {0}（{1}）' -f $state.Server, $tail) -ForegroundColor Green
  } else {
    $tail = if ($state.Server) { ('，上次地址 ' + $state.Server) } else { '' }
    Write-Host ('  代理：已关闭' + $tail) -ForegroundColor Gray
  }
  if ($state.Pac) { Write-Host ('  PAC 自动脚本：{0}' -f $state.Pac) -ForegroundColor Yellow }

  $lines = Read-HostsLines
  $mine = @($lines | Where-Object { $_ -like "*$Tag*" -and $_ -notlike "*generated*" })
  if ($mine.Count -gt 0) {
    $stamp = ''
    foreach ($l in $lines) { if ($l -like "$Tag generated *") { $stamp = $l -replace '^.*generated ', '' } }
    Write-Host ('  GitHub 加速：已启用（{0} 条域名，生成于 {1}）' -f $mine.Count, $stamp) -ForegroundColor Green
  } else {
    Write-Host '  GitHub 加速：未启用' -ForegroundColor Gray
  }
  Write-Host ''
}

function Show-Menu {
  Write-Host ''
  Write-Host '  GitHub 工具箱' -ForegroundColor Cyan
  Write-Host '  ---------------------------------------------------' -ForegroundColor DarkGray
  Write-Host '  1  加速 GitHub     写 hosts，只影响 GitHub 域名'
  Write-Host '  2  还原 hosts      删掉加速条目'
  Write-Host '  3  开系统代理      自动找本机代理端口（全机生效）'
  Write-Host '  4  关系统代理      恢复直连'
  Write-Host '  5  看当前状态'
  Write-Host '  0  退出'
  Write-Host '  ---------------------------------------------------' -ForegroundColor DarkGray
}

# ---------------------------------------------------------------- 主流程
if ($Action -eq 'menu') {
  while ($true) {
    Show-Menu
    $c = ''
    try { $c = (Read-Host '  输入数字').Trim() } catch { return }
    if ($c -eq '' -or $c -eq '0') { return }
    if ($c -eq '1' -or $c -eq '2') {
      $act = if ($c -eq '1') { 'accel' } else { 'restore' }
      if (Test-Admin) {
        if ($act -eq 'accel') { Invoke-Apply } else { Invoke-Restore }
      } elseif (Start-Elevated $act) {
        return
      } else {
        Write-Host '  没拿到管理员权限：右键 RUN.bat → 以管理员身份运行。' -ForegroundColor Red
      }
    } else {
      switch ($c) {
        '3' { Invoke-ProxyOn -FixedPort $Port }
        '4' { Invoke-ProxyOff }
        '5' { Show-Status }
        default { Write-Host '  没有这个选项，输入 0-5。' -ForegroundColor Yellow }
      }
    }
    [void](Read-Host '  按回车返回菜单')
  }
}

if ($Action -eq 'accel' -or $Action -eq 'restore') {
  if (-not (Test-Admin) -and -not $DryRun) {
    if (-not (Start-Elevated $Action)) {
      Write-Host '  没拿到管理员权限：右键 RUN.bat → 以管理员身份运行。' -ForegroundColor Red
    }
    return
  }
  if ($Action -eq 'accel') { Invoke-Apply } else { Invoke-Restore }
} elseif ($Action -eq 'on') {
  Invoke-ProxyOn -FixedPort $Port
} elseif ($Action -eq 'off') {
  Invoke-ProxyOff
} elseif ($Action -eq 'toggle') {
  $state = Get-ProxyState
  if ($state.Enable -eq 1) { Invoke-ProxyOff } else { Invoke-ProxyOn -FixedPort $Port }
} elseif ($Action -eq 'status') {
  Show-Status
}

if (-not $DryRun -and -not $NoPause) {
  Write-Host ''
  try { [void](Read-Host '  按回车关闭窗口') } catch { }
}
