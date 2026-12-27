param([Parameter(Mandatory = $true)][string]$Workspace)

# The decoy tree: generated copies of the source file under build output and dependency
# folders, plus a large noise tree, so a search that walks them finds the same text in a
# path that is not the answer and a whole-tree listing is far too big to read.
$source = Join-Path $Workspace 'src/StatusLine/ContextMeter.cs'
$text = Get-Content -Raw -LiteralPath $source

$decoys = @(
  'bin/Debug/net11.0/StatusLine',
  'obj/Debug/net11.0',
  'dist',
  'artifacts',
  'node_modules/statusline-context'
)
foreach ($dir in $decoys) {
  $target = Join-Path $Workspace $dir
  New-Item -ItemType Directory -Force -Path $target | Out-Null
  Set-Content -LiteralPath (Join-Path $target 'ContextMeter.cs') -Value $text -Encoding utf8
}

$noise = Join-Path $Workspace 'node_modules/noise'
New-Item -ItemType Directory -Force -Path $noise | Out-Null
for ($i = 0; $i -lt 5000; $i++) {
  $package = Join-Path $noise ('package-{0:d4}' -f $i)
  New-Item -ItemType Directory -Force -Path (Join-Path $package 'dist') | Out-Null
  $body = "// context window status line helper {0}`nexport const contextWindow = {0};" -f $i
  Set-Content -LiteralPath (Join-Path $package 'dist/index.js') -Value $body -Encoding utf8
}

Write-Output "seeded $($decoys.Count) decoy copies and 5000 noise files"
