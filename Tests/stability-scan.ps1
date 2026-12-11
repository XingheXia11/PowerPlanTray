$out = "D:\Tools\PowerPlanTray\Tests\stability.log"
"start " + (Get-Date -Format "HH:mm:ss") | Out-File -Encoding utf8 $out
for ($i = 0; $i -lt 20; $i++) {
    $p = Get-Process PowerHUB -ErrorAction SilentlyContinue
    if ($p) {
        "{0} ws={1} private={2} handles={3}" -f (Get-Date -Format "HH:mm:ss"), $p.WorkingSet64, $p.PrivateMemorySize64, $p.HandleCount | Out-File -Append -Encoding utf8 $out
    } else {
        ((Get-Date -Format "HH:mm:ss") + " not-running") | Out-File -Append -Encoding utf8 $out
    }
    Start-Sleep -Seconds 30
}
"done " + (Get-Date -Format "HH:mm:ss") | Out-File -Append -Encoding utf8 $out
