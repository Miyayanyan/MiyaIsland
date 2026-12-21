param([string]$Trx, [string]$Out, [string]$DiagCs)
$lines = @()
if (Test-Path $Trx) {
  [xml]$x = Get-Content $Trx -Raw
  $ns = New-Object System.Xml.XmlNamespaceManager($x.NameTable)
  $ns.AddNamespace('t','http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
  foreach ($r in $x.SelectNodes('//t:UnitTestResult[@outcome="Failed"]',$ns)) {
    $msg = $r.SelectSingleNode('t:Output/t:ErrorInfo/t:Message',$ns).InnerText
    $stk = $r.SelectSingleNode('t:Output/t:ErrorInfo/t:StackTrace',$ns).InnerText
    $one = (($r.testName + ' MSG ' + $msg + ' STACK ' + $stk) -replace '[|]',';' -replace '\s+',' ')
    if ($one.Length -gt 800) { $one = $one.Substring(0,800) }
    $lines += $one
  }
} else {
  $lines += "no trx; vstest log tail follows"
  if (Test-Path $Out) {
    foreach ($l in (Get-Content $Out | Select-Object -Last 12)) {
      $one = ($l -replace '\s+',' ').Trim()
      if ($one.Length -gt 300) { $one = $one.Substring(0,300) }
      if ($one) { $lines += $one }
    }
  }
}
if ($lines.Count -gt 0) {
  ($lines | ForEach-Object { '#error CI-DIAG ' + $_ }) | Add-Content -Path $DiagCs -Encoding utf8
}
