$ErrorActionPreference = 'Stop'

$projectRoot = [System.IO.Path]::GetFullPath($PSScriptRoot)
$buildDirectory = [System.IO.Path]::GetFullPath((Join-Path $projectRoot 'bin'))
$expectedDirectory = [System.IO.Path]::Combine($projectRoot, 'bin')
if (-not [string]::Equals($buildDirectory, $expectedDirectory, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'ビルド出力先を確認できません。'
}

if (Test-Path -LiteralPath $buildDirectory) {
    $item = Get-Item -LiteralPath $buildDirectory -Force
    if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'bin がリンクのため、削除を中止しました。'
    }
    $links = @(Get-ChildItem -LiteralPath $buildDirectory -Force -Recurse | Where-Object { ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0 })
    if ($links.Count -gt 0) { throw 'bin 内にリンクがあるため、削除を中止しました。' }
    $prefix = $buildDirectory.TrimEnd('\') + '\'
    $running = @(Get-Process -Name Seeker -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) })
    if ($running.Count -gt 0) { throw 'ビルド出力内の Seeker が実行中です。アプリを閉じてから再実行してください。' }
    Remove-Item -LiteralPath $buildDirectory -Recurse -Force
}

$outputDirectory = (Join-Path $buildDirectory 'current') + [System.IO.Path]::DirectorySeparatorChar
$arguments = @('build', (Join-Path $projectRoot 'Seeker.csproj'), '-c', 'Release', '--self-contained', 'true', '-o', $outputDirectory, '-p:NuGetAudit=false')
if (Test-Path -LiteralPath (Join-Path $projectRoot 'obj\project.assets.json')) { $arguments += '--no-restore' }
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "ビルドに失敗しました (終了コード $LASTEXITCODE)。" }
