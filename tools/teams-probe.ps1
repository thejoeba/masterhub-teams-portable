# Read-only look at how this PC's Teams build names its Chat button and chat rows, for fixing
# omh-winaudio when a Teams build differs. Presses nothing. Run with Teams open on Chat:
#   irm https://raw.githubusercontent.com/thejoeba/masterhub-teams-portable/main/tools/teams-probe.ps1 | iex
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [Windows.Automation.AutomationElement]; $S = [Windows.Automation.TreeScope]; $C = [Windows.Automation.ControlType]
$procs = Get-Process ms-teams, msteams -ErrorAction SilentlyContinue
"Teams processes: " + (($procs | ForEach-Object { $_.Name }) -join ', ')
$ids = $procs.Id
foreach ($w in $A::RootElement.FindAll($S::Children, [Windows.Automation.Condition]::TrueCondition)) {
    if ($ids -notcontains $w.Current.ProcessId) { continue }
    "WINDOW: '" + $w.Current.Name + "'"
    foreach ($e in $w.FindAll($S::Descendants, [Windows.Automation.Condition]::TrueCondition)) {
        $c = $e.Current
        if ($c.Name -match '^(Chat|Activity|Calendar|Calls|Teams)\b' -and $c.ControlType -ne $C::TreeItem) {
            "  RAIL: [" + $c.ControlType.ProgrammaticName + "] '" + $c.Name.Substring(0, [Math]::Min(40, $c.Name.Length)) + "' id=" + $c.AutomationId
        }
    }
    $items = $w.FindAll($S::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, $C::TreeItem)))
    "  TreeItems: " + $items.Count
    $items | Select-Object -First 8 | ForEach-Object { "  ROW: " + (($_.Current.Name -split ' ')[0..1] -join ' ') }
}
