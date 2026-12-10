# Discovery for the development-output scope of Reset-CSweetLocal.ps1.
function Test-CSweetResetOutputDirectory([IO.DirectoryInfo] $Directory, [switch] $Scratch) {
    if ($Directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
    if ($Scratch) {
        if ($Directory.Name -notlike 'csweet-*') { return $false }
        $children = @($Directory.GetFileSystemInfos())
        if (!@($children | Where-Object Name -eq 'bin').Count) { return $false }
        foreach ($child in $children) {
            if ($child -isnot [IO.DirectoryInfo] -or $child.Name -notin @('bin','obj','publish')) { return $false }
        }
    } elseif ($Directory.Name -notin @('bin','obj','publish') -and $Directory.Name -notmatch '^pub(?:lish)?-.+') { return $false }

    $owned = $false
    $pending = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $pending.Push($Directory)
    while ($pending.Count) {
        foreach ($item in $pending.Pop().EnumerateFileSystemInfos()) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $item.Name -in @('.git','.hg','.svn','node_modules') -or
                $item.Extension -match '^\.(a?vhdx?|patch|diff|csproj|slnx?)$') { return $false }
            if ($item -is [IO.DirectoryInfo]) { $pending.Push($item); continue }
            if ($Scratch) {
                if ($item.Name -like 'CSweet.*.dll') { $owned = $true }
            } elseif ($Directory.Name -eq 'obj') {
                if ($item.Name -like 'CSweet.*.csproj.nuget.g.props') { $owned = $true }
            } elseif ($item.Name -like 'CSweet.*.deps.json') {
                $assembly = $item.FullName.Substring(0, $item.FullName.Length - '.deps.json'.Length) + '.dll'
                # Custom publish destinations need the application at the root of the destination.
                if (($Directory.Name -in @('bin','publish') -or $item.DirectoryName -eq $Directory.FullName) -and
                    [IO.File]::Exists($assembly)) { $owned = $true }
            }
        }
    }
    return $owned
}

function Get-CSweetResetHiddenBuildTargets([string] $Repository) {
    $pending = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    foreach ($name in @('.artifacts','.tmp')) {
        $root = Join-Path $Repository $name
        if (Test-Path -LiteralPath $root -PathType Container) { $pending.Push([IO.DirectoryInfo]::new($root)) }
    }
    while ($pending.Count) {
        $dir = $pending.Pop()
        if (($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $dir.Name -in @('.git','.svn','.hg','node_modules') -or
            $dir.GetFileSystemInfos('.git').Length) { continue }
        if ($dir.Name -in @('bin','obj','publish') -or $dir.Name -match '^pub(?:lish)?-.+') {
            if (Test-CSweetResetOutputDirectory $dir) { $dir.FullName; continue }
            if ($dir.Name -in @('bin','obj','publish')) { continue }
        }
        foreach ($child in $dir.EnumerateDirectories()) { $pending.Push($child) }
    }
}

function Get-CSweetResetScratchBuildTargets([string] $Root) {
    if (!(Test-Path -LiteralPath $Root -PathType Container)) { return }
    Assert-CSweetResetPath $Root $Root
    foreach ($dir in ([IO.DirectoryInfo]::new($Root)).EnumerateDirectories('csweet-*')) {
        if (Test-CSweetResetOutputDirectory $dir -Scratch) { $dir.FullName }
    }
}

function Test-CSweetResetAspireLog([string] $Path, [string] $TemporaryRoot, [string] $Repository) {
    $file = [IO.FileInfo]::new($Path)
    if (!$file.Exists -or $file.Directory.Parent.FullName -ine $TemporaryRoot -or
        $file.Directory.Name -notmatch '^aspire-dcp[a-z0-9]+\.[a-z0-9]+$' -or
        $file.Name -notmatch '^([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})_out$') { return $false }
    $metadata = Join-Path $file.DirectoryName ('resource-executable-' + $Matches[1] + '.log')
    Assert-CSweetResetPath $Path $TemporaryRoot
    if (!(Test-Path -LiteralPath $metadata -PathType Leaf)) { return $false }
    Assert-CSweetResetPath $metadata $TemporaryRoot
    # DCP's start record contains Cmd/Args. A retained stop record may have only Command.
    $project = [regex]::Escape((Join-Path $Repository 'src\')) + '(CSweet\.[\w.]+)\\\1\.csproj'
    $reader = [IO.File]::OpenText($metadata)
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            $fields = $line -split "`t", 5
            if ($fields.Count -ne 5 -or $fields[2] -ne 'ExecutableReconciler') { continue }
            try { $record = $fields[4] | ConvertFrom-Json -ErrorAction Stop } catch { continue }
            if ($null -eq $record) { continue }
            if ($record.PSObject.Properties['Args'] -and $record.PSObject.Properties['Cmd'] -and
                [IO.Path]::GetFileName($record.Cmd) -ieq 'dotnet.exe' -and $record.Args.Count -ge 3 -and
                $record.Args[0] -eq 'run' -and $record.Args[1] -eq '--project' -and $record.Args[2] -match "^$project$") { return $true }
            if ($record.PSObject.Properties['Command'] -and
                $record.Command -match ('^(?:"?[^"]*\\)?dotnet\.exe"?\s+run\s+--project\s+"?' + $project + '"?(?:\s|$)')) { return $true }
        }
    } finally { $reader.Dispose() }
    return $false
}

function Get-CSweetResetAspireLogs([string] $TemporaryRoot, [string] $Repository) {
    if (!(Test-Path -LiteralPath $TemporaryRoot -PathType Container)) { return }
    Assert-CSweetResetPath $TemporaryRoot $TemporaryRoot
    foreach ($dir in ([IO.DirectoryInfo]::new($TemporaryRoot)).EnumerateDirectories('aspire-dcp*')) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        foreach ($file in $dir.EnumerateFiles('*_out')) {
            if (Test-CSweetResetAspireLog $file.FullName $TemporaryRoot $Repository) { $file.FullName }
        }
    }
}
