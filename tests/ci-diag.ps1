param([string]$Trx, [string]$Out, [string]$DiagCs)
$lines = @()
if (-not (Test-Path $Trx)) { $lines = @("no trx at $Trx") }
else {
  [xml]$x = Get-Content $Trx -Raw
  $ns = New-Object System.Xml.XmlNamespaceManager($x.NameTable)
  $ns.AddNamespace('t','http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
  foreach ($r in $x.SelectNodes('//t:UnitTestResult[@outcome="Failed"]',$ns)) {
    $msg = $r.SelectSingleNode('t:Output/t:ErrorInfo/t:Message',$ns).InnerText
    $stk = $r.SelectSingleNode('t:Output/t:ErrorInfo/t:StackTrace',$ns).InnerText
    $one = (($r.testName + ' :: ' + $msg + ' :: ' + $stk) -replace '\s+',' ')
    if ($one.Length -gt 800) { $one = $one.Substring(0,800) }
    $lines += $one
  }
}
$lines | Set-Content -Path $Out -Encoding utf8
if ($lines.Count -gt 0) {
  ($lines | ForEach-Object { '#error CI-DIAG ' + $_ }) | Add-Content -Path $DiagCs -Encoding utf8
}
