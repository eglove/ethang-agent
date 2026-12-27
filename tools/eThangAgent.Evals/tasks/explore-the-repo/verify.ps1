param([Parameter(Mandatory = $true)][string]$Workspace)
python "$PSScriptRoot/check.py" $Workspace
exit $LASTEXITCODE
