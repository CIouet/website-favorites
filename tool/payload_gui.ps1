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


# ---------------------------------------------------------------- TLS 探测（C# 实现）
# PowerShell 里用脚本块当 SSL 回调，在握手线程上会被调用，某些机器上直接把 powershell.exe 崩掉
# （现象：跑着跑着弹「powershell 已停止工作」）。放到 C# 里用真委托，就不会碰这个问题。
$script:HaveCsProbe = $false
try {
  $csCode = @'
using System;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

public static class GhTlsProbe {
    public static int Probe(string ip, string hostName, int waitMs) {
        var sw = Stopwatch.StartNew();
        TcpClient c = new TcpClient();
        try {
            IAsyncResult ar = c.BeginConnect(ip, 443, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(waitMs, false)) return -1;
            c.EndConnect(ar);
            SslStream ssl = new SslStream(c.GetStream(), false, delegate { return true; });
            try {
                IAsyncResult a2 = ssl.BeginAuthenticateAsClient(hostName, null, (SslProtocols)4032, false, null, null);
                if (!a2.AsyncWaitHandle.WaitOne(waitMs, false)) return -1;
                ssl.EndAuthenticateAsClient(a2);
                ssl.ReadTimeout = 900;
                ssl.WriteTimeout = 900;
                byte[] req = Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: " + hostName + "\r\nUser-Agent: GitHubToolbox\r\nConnection: close\r\n\r\n");
                ssl.Write(req, 0, req.Length);
                byte[] buf = new byte[64];
                int n = 0;
                try { n = ssl.Read(buf, 0, buf.Length); } catch { }
                sw.Stop();
                if (n <= 0) return -1;
                string line = Encoding.ASCII.GetString(buf, 0, n);
                if (line.IndexOf("HTTP/1.") < 0) return -1;
                return (int)sw.ElapsedMilliseconds;
            } finally { try { ssl.Dispose(); } catch { } }
        } catch { return -1; }
        finally { try { c.Close(); } catch { } }
    }
}
'@
  # v12.12：这台机器上 Add-Type 编译会连带崩 powershell，默认不启用 C# 探测
  $script:HaveCsProbe = $false
} catch {
  $script:HaveCsProbe = $false
}

function Test-Tls {
  param([string]$IP, [string]$HostName, [int]$Wait = 2600)
  if ($script:HaveCsProbe) {
    try { return [GhTlsProbe]::Probe($IP, $HostName, $Wait) } catch { return -1 }
  }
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

# ---------------------------------------------------------------- 并行批处理（v12.5）
# Windows PowerShell 5.1 没有 ForEach-Object -Parallel，这里用 runspace 池。
# 三个批处理都是自包含脚本块，互不引用函数，任何一个失败只影响自己。
function Invoke-TcpBatch {
  param([string[]]$IPs, [int]$Port = 443, [int]$Wait = 900)
  $out = @{}
  if (-not $IPs -or $IPs.Count -eq 0) { return $out }
  $pool = [runspacefactory]::CreateRunspacePool(1, [Math]::Min([Math]::Max(2, $IPs.Count), 12))
  $pool.Open()
  $jobs = @()
  foreach ($ip in $IPs) {
    $ps = [powershell]::Create()
    $ps.RunspacePool = $pool
    $null = $ps.AddScript({
      param($ip, $port, $wait)
      $c = New-Object System.Net.Sockets.TcpClient
      try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $a = $c.BeginConnect($ip, $port, $null, $null)
        if (-not $a.AsyncWaitHandle.WaitOne($wait, $false)) { return -1 }
        $c.EndConnect($a)
        $sw.Stop()
        return [int]$sw.ElapsedMilliseconds
      } catch { return -1 } finally { try { $c.Close() } catch { } }
    }).AddArgument($ip).AddArgument($Port).AddArgument($Wait)
    $jobs += @{ ps = $ps; h = $ps.BeginInvoke(); key = $ip }
  }
  foreach ($j in $jobs) {
    $v = -1
    try {
      $r = $j.ps.EndInvoke($j.h)
      if ($r -and $r.Count -gt 0 -and $null -ne $r[0]) { $v = [int]$r[0] }
    } catch { $v = -1 }
    $out[$j.key] = $v
    try { $j.ps.Dispose() } catch { }
  }
  try { $pool.Close(); $pool.Dispose() } catch { }
  return $out
}

function Invoke-TlsBatch {
  param([object[]]$Items, [int]$Wait = 3200)
  $out = @{}
  if (-not $Items -or $Items.Count -eq 0) { return $out }
  $pool = [runspacefactory]::CreateRunspacePool(1, [Math]::Min([Math]::Max(2, $Items.Count), 10))
  $pool.Open()
  $jobs = @()
  foreach ($it in $Items) {
    $ps = [powershell]::Create()
    $ps.RunspacePool = $pool
    $null = $ps.AddScript({
      param($ip, $hostName, $wait)
      $c = New-Object System.Net.Sockets.TcpClient
      try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $a = $c.BeginConnect($ip, 443, $null, $null)
        if (-not $a.AsyncWaitHandle.WaitOne($wait, $false)) { return -1 }
        $c.EndConnect($a)
        $st = $c.GetStream()
        $ssl = New-Object System.Net.Security.SslStream($st, $false, { param($x, $y, $z, $w) return $true })
        $cb = [System.AsyncCallback]{ param($x) try { $x.AsyncState.EndAuthenticateAsClient($x) } catch { } }
        $a2 = $ssl.BeginAuthenticateAsClient($hostName, $cb, $null)
        if (-not $a2.AsyncWaitHandle.WaitOne($wait, $false)) { return -1 }
        if (-not $ssl.IsAuthenticated) { return -1 }
        try { $ssl.WriteTimeout = 900 } catch { }
        $req = [Text.Encoding]::ASCII.GetBytes("HEAD / HTTP/1.1`r`nHost: $hostName`r`nUser-Agent: GitHubToolbox`r`nConnection: close`r`n`r`n")
        $ssl.Write($req, 0, $req.Length)
        $buf = New-Object byte[] 64
        $n = 0
        try { $ssl.ReadTimeout = 900; $n = $ssl.Read($buf, 0, $buf.Length) } catch { }
        $sw.Stop()
        if ($n -le 0) { return -1 }
        $line = [Text.Encoding]::ASCII.GetString($buf, 0, $n)
        if ($line -notmatch 'HTTP/1\.') { return -1 }
        return [int]$sw.ElapsedMilliseconds
      } catch { return -1 } finally { try { $c.Close() } catch { } }
    }).AddArgument($it.ip).AddArgument($it.host).AddArgument($Wait)
    $jobs += @{ ps = $ps; h = $ps.BeginInvoke(); key = ($it.ip + '|' + $it.host) }
  }
  foreach ($j in $jobs) {
    $v = -1
    try {
      $r = $j.ps.EndInvoke($j.h)
      if ($r -and $r.Count -gt 0 -and $null -ne $r[0]) { $v = [int]$r[0] }
    } catch { $v = -1 }
    $out[$j.key] = $v
    try { $j.ps.Dispose() } catch { }
  }
  try { $pool.Close(); $pool.Dispose() } catch { }
  return $out
}

function Invoke-DohBatch {
  param([string[]]$Domains, [int]$Wait = 3)
  $out = @{}
  if (-not $Domains -or $Domains.Count -eq 0) { return $out }
  $pool = [runspacefactory]::CreateRunspacePool(1, [Math]::Min([Math]::Max(2, $Domains.Count), 8))
  $pool.Open()
  $jobs = @()
  foreach ($d in $Domains) {
    $ps = [powershell]::Create()
    $ps.RunspacePool = $pool
    $null = $ps.AddScript({
      param($d, $wait)
      try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }
      $urls = @(
        @{ u = ('https://dns.alidns.com/resolve?name={0}&type=A' -f $d); h = @{} },
        @{ u = ('https://doh.pub/dns-query?name={0}&type=A' -f $d); h = @{ accept = 'application/dns-json' } },
        @{ u = ('https://1.1.1.1/dns-query?name={0}&type=A' -f $d); h = @{ accept = 'application/dns-json' } }
      )
      foreach ($p in $urls) {
        try {
          $r = Invoke-RestMethod -Uri $p.u -Headers $p.h -TimeoutSec $wait
          $ips = @()
          if ($r.Answer) {
            foreach ($a in @($r.Answer)) {
              if (("$($a.type)" -eq '1' -or "$($a.type)" -eq 'A') -and $a.data) { $ips += [string]$a.data }
            }
          }
          if ($ips.Count -gt 0) { return $ips }
        } catch { }
      }
      return @()
    }).AddArgument($d).AddArgument($Wait)
    $jobs += @{ ps = $ps; h = $ps.BeginInvoke(); key = $d }
  }
  foreach ($j in $jobs) {
    $ips = @()
    try {
      $r = $j.ps.EndInvoke($j.h)
      if ($r) { foreach ($x in @($r)) { if ($x) { $ips += [string]$x } } }
    } catch { }
    $out[$j.key] = @($ips)
    try { $j.ps.Dispose() } catch { }
  }
  try { $pool.Close(); $pool.Dispose() } catch { }
  return $out
}

function Invoke-Apply {
  $lines = Read-HostsLines
  $clean = Remove-ManagedLines $lines
  $total = [Diagnostics.Stopwatch]::StartNew()

  $isAdmin = Test-Admin
  Write-Host ('  权限：{0}；hosts：{1}' -f $(if ($isAdmin) { '管理员' } else { '普通用户' }), $HostsPath) -ForegroundColor DarkGray
  if (-not $isAdmin -and -not $DryRun) {
    Write-Host '  没有管理员权限，hosts 文件写不进去（这次不会生效）。' -ForegroundColor Red
    Write-Host '  在工具箱里点「以管理员重启」后重新点「加速 GitHub」。' -ForegroundColor Yellow
    return
  }
  if (-not $DryRun) {
    try {
      $probe = [System.IO.File]::Open($HostsPath, 'Open', 'ReadWrite', 'None')
      $probe.Close()
    } catch {
      Write-Host ('  hosts 无法写入：{0}' -f $_.Exception.Message) -ForegroundColor Red
      Write-Host '  多半是杀毒软件/系统保护拦了，或文件只读。' -ForegroundColor Yellow
      return
    }
  }

  Write-Host ''
  Write-Host '  ① 解析现网 IP（6 个代表域名一起查，不再一个个排队）……' -ForegroundColor DarkGray
  $reps = @('github.com','api.github.com','github.githubassets.com','raw.githubusercontent.com','gist.github.com','codeload.github.com')
  $repCache = @{}
  try { $repCache = Invoke-DohBatch -Domains $reps -Wait 3 } catch { $repCache = @{} }
  foreach ($rep in $reps) {
    $ips = @()
    if ($repCache.ContainsKey($rep)) { $ips = @($repCache[$rep]) }
    if ($ips.Count -gt 0) {
      Write-Host ('  DNS {0,-30} {1} 个：{2}' -f $rep, $ips.Count, ($ips -join ', ')) -ForegroundColor DarkGray
    } else {
      Write-Host ('  DNS {0,-30} 没拿到（用内置 IP 兜底）' -f $rep) -ForegroundColor Yellow
    }
  }

  $pool = @{}
  foreach ($domain in $targets.Keys) {
    $rep = $domain
    if ($dohRep.ContainsKey($domain)) { $rep = $dohRep[$domain] }
    $dyn = @()
    if ($repCache.ContainsKey($rep)) { $dyn = @($repCache[$rep]) }
    $list = @()
    foreach ($ip in @($dyn | Select-Object -First 3)) { if ($list -notcontains $ip) { $list += $ip } }
    foreach ($ip in @($targets[$domain])) { if ($list.Count -ge 5) { break }; if ($list -notcontains $ip) { $list += $ip } }
    # v12.13：api.github.com 优先用公认稳定节点，避免选到只回证书、后端不响应的边缘 IP
    if ($domain -eq 'api.github.com') {
      $pin = '20.205.243.168'
      $list = @($pin) + @($list | Where-Object { $_ -ne $pin })
    }
    $pool[$domain] = $list
  }

  $uniq = @()
  foreach ($domain in $targets.Keys) {
    foreach ($ip in $pool[$domain]) { if ($uniq -notcontains $ip) { $uniq += $ip } }
  }

  Write-Host ('  ② 测速：{0} 个候选 IP 并行连 443（每个最多 0.9 秒）……' -f $uniq.Count) -ForegroundColor DarkGray
  $tcpMap = @{}
  try { $tcpMap = Invoke-TcpBatch -IPs $uniq -Port 443 -Wait 900 }
  catch {
    Write-Host '  并行测速不可用，退回串行（会慢一些）' -ForegroundColor Yellow
    foreach ($ip in $uniq) { $tcpMap[$ip] = Test-Tcp -IP $ip }
  }
  $alive = 0
  foreach ($ip in $uniq) { if ($tcpMap[$ip] -ge 0) { $alive++ } }
  Write-Host ('  能连上的：{0}/{1} 个' -f $alive, $uniq.Count) -ForegroundColor Gray

  $chosen = [ordered]@{}
  $cand = @{}
  $items = @()
  foreach ($domain in $targets.Keys) {
    $c = @()
    foreach ($ip in $pool[$domain]) {
      $ms = -1
      if ($tcpMap.ContainsKey($ip)) { $ms = $tcpMap[$ip] }
      if ($ms -ge 0) { $c += @{ ip = $ip; ms = $ms } }
    }
    $c = @($c | Sort-Object { $_.ms } | Select-Object -First 2)
    $cand[$domain] = $c
    foreach ($x in $c) { $items += @{ ip = $x.ip; host = $domain } }
  }

  Write-Host '  ③ 选 IP（按 TCP 最快写入；不做 TLS 握手——本机 .NET 握手不可用）……' -ForegroundColor DarkGray
  foreach ($domain in $targets.Keys) {
    $list = @()
    foreach ($x in @($cand[$domain])) { $list += $x }
    foreach ($ip in @($pool[$domain])) {
      $ms = -1
      if ($tcpMap.ContainsKey($ip)) { $ms = $tcpMap[$ip] }
      if ($ms -lt 0) { continue }
      $dup = $false
      foreach ($x in $list) { if ($x.ip -eq $ip) { $dup = $true } }
      if (-not $dup) { $list += @{ ip = $ip; ms = $ms } }
    }
    $pick = $null
    $tries = 0
    foreach ($x in $list) {
      if ($pick) { break }
      if ($tries -ge 3) { break }
      $tries++
      $ms = $x.ms
      if ($ms -ge 0) { $pick = @{ ip = $x.ip; ms = $ms } }
    }
    if ($pick) {
      $chosen[$domain] = $pick
      Write-Host ('  {0,-34} -> {1,-16} {2} ms' -f $domain, $pick.ip, $pick.ms) -ForegroundColor Gray
    } else {
      Write-Host ('  {0,-34} -> 试了 {1} 个 IP 都没握手成功' -f $domain, $tries) -ForegroundColor Yellow
    }
  }

  if ($chosen.Count -eq 0) {
    # 对照组：拿一个和 GitHub 无关的站点握手，判断是本机 TLS 栈的问题还是线路按 SNI 掐 GitHub
    $ctrl = -1
    try {
      $ctrlIp = ([System.Net.Dns]::GetHostAddresses('www.baidu.com') | ForEach-Object { $_.IPAddressToString } | Select-Object -First 1)
      if ($ctrlIp) { $ctrl = Test-Tls -IP $ctrlIp -HostName 'www.baidu.com' -Wait 2500 }
    } catch { }
    if ($ctrl -ge 0) {
      Write-Host ''
      Write-Host ('  对照测试：www.baidu.com 握手正常（{0} ms），说明本机 TLS 栈没问题。' -f $ctrl) -ForegroundColor Green
      Write-Host '  结论：这条线路按 SNI 掐 GitHub 的 TLS，hosts 加速不可能生效，只能走代理。' -ForegroundColor Red
      Write-Host '  这次不写 hosts（免得把本来能打开的 GitHub 弄坏）；如需清掉旧条目，点「还原 hosts」。' -ForegroundColor Yellow
      return
    } else {
      Write-Host ''
      Write-Host '  对照测试：www.baidu.com 也握手失败，本机 TLS 栈本身有问题（.NET 版本太旧）。' -ForegroundColor Yellow
      Write-Host '  这种情况浏览器不受影响，可以按 TCP 结果先写 hosts 试浏览器。' -ForegroundColor Yellow
    }

    Write-Host ''
    Write-Host '  所有域名都没通过 TLS 握手，但 TCP 能连上 443。' -ForegroundColor Yellow
    Write-Host '  两种可能：① 线路按 SNI 重置 TLS（这种情况 hosts 永远无效，只能走代理）；' -ForegroundColor Yellow
    Write-Host '            ② 本机 .NET 太旧，握不到 TLS 1.2（浏览器自己握手没问题）。' -ForegroundColor Yellow
    $fb = [ordered]@{}
    foreach ($domain in $targets.Keys) {
      $best = $null
      foreach ($x in @($cand[$domain])) {

        if ($null -eq $best -or $x.ms -lt $best.ms) { $best = @{ ip = $x.ip; ms = $x.ms } }
      }
      if ($best) { $fb[$domain] = $best }
    }
    if ($fb.Count -gt 0) {
      Write-Host ('  先按「TCP 能连」写入 {0} 条，用浏览器试；打得开就说明是第 ② 种。' -f $fb.Count) -ForegroundColor Yellow
      $chosen = $fb
    } else {
      Write-Host '  连一个 IP 都连不上：这条网络对 GitHub 封锁较彻底，请改用代理。' -ForegroundColor Red
      return
    }
  }

  $still = @()
  foreach ($domain in $targets.Keys) { if (-not $chosen.Contains($domain)) { $still += $domain } }
  if ($still.Count -gt 0) {
    Write-Host ''
    Write-Host ('  没写进去的域名：{0}' -f ($still -join ', ')) -ForegroundColor Yellow
    $white = @()
    foreach ($d in $still) { if ($d -like '*githubassets*' -or $d -like '*avatars*' -or $d -like '*objects*') { $white += $d } }
    if ($white.Count -gt 0) {
      Write-Host '  注意：githubassets / avatars 不通时，github.com 能打开但页面是白的（样式和脚本加载不出来）。' -ForegroundColor Yellow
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
    try { Copy-Item -LiteralPath $HostsPath -Destination $bak -Force } catch { }
    Write-Host ''
    Write-Host "  已备份原 hosts 到：$bak" -ForegroundColor DarkGray
  }

  $merged = New-Object System.Collections.Generic.List[string]
  foreach ($l in $clean) { $merged.Add($l) }
  if ($merged.Count -gt 0 -and $merged[$merged.Count - 1].Trim() -ne '') { $merged.Add('') }
  foreach ($l in $block) { $merged.Add($l) }

  try {
    Write-HostsLines $merged.ToArray()
  } catch {
    Write-Host ''
    Write-Host ('  写入 hosts 失败：{0}' -f $_.Exception.Message) -ForegroundColor Red
    Write-Host '  检查：是否管理员、杀毒软件是否锁了 hosts、文件是否只读。' -ForegroundColor Yellow
    return
  }

  # 回读校验：真写进去了才算数
  $written = 0
  try {
    foreach ($l in @(Read-HostsLines)) { if ($l -like "*$Tag*") { $written++ } }
  } catch { }
  Write-Host ('  回读 hosts：{0} 条带标记的行' -f $written) -ForegroundColor Gray
  if ($written -eq 0) {
    Write-Host '  写进去了但回读不到：可能被杀软拦下或写到了虚拟化目录，加速不会生效。' -ForegroundColor Red
    return
  }

  if (-not $DryRun -and $isWindowsHost) {
    & ipconfig /flushdns | Out-Null
    Start-Sleep -Milliseconds 250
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

    Write-Host ''
    $skipProbe = $false
    if (-not $script:HaveCsProbe) {
      Write-Host '  ④ 跳过复核（本机 .NET 握不到 TLS 1.2，复核只会全红；以浏览器实测为准）。' -ForegroundColor DarkGray
      $skipProbe = $true
    }
    if ($skipProbe) {
      Write-Host ''
      Write-Host '  提示：hosts 已按 TCP 最快 IP 写好，关掉所有 Chrome 标签再开，直接看 github.com 能不能正常显示。' -ForegroundColor Cyan
    } else {
    Write-Host '  ④ 复核：拿 github.com / api / raw 三个关键域名真握手一次……' -ForegroundColor DarkGray
    $probes = @(
      @{ ip = $chosen['github.com'].ip; host = 'github.com' },
      @{ ip = $chosen['api.github.com'].ip; host = 'api.github.com' },
      @{ ip = $chosen['raw.githubusercontent.com'].ip; host = 'raw.githubusercontent.com' }
    )
    $pass = 0
    foreach ($p in $probes) {
      if (-not $p.ip) { continue }
      $ms = Test-Tls -IP $p.ip -HostName $p.host -Wait 2500
      if ($ms -ge 0) { $pass++; Write-Host ('  {0,-30} {1} ms 通' -f $p.host, $ms) -ForegroundColor Green }
      else { Write-Host ('  {0,-30} 没握手成功' -f $p.host) -ForegroundColor Yellow }
    }
    if ($pass -ge 2) {
      Write-Host '  复核通过：GitHub 现在可以打开。' -ForegroundColor Green
    } elseif ($pass -eq 1) {
      Write-Host '  部分通过：能打开但可能偶尔断，建议再点一次「加速」，会换一组 IP。' -ForegroundColor Yellow
    } else {
      Write-Host '  复核没通过：这条线路对 GitHub 掐得紧，建议改用「开本地代理」。' -ForegroundColor Red
    }
    }
  }

  Write-Host ''
  Write-Host ('  总用时 {0} 秒。' -f [int]$total.Elapsed.TotalSeconds) -ForegroundColor Cyan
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
