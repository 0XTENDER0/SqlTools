$Root = Get-Location
$Output = Join-Path $Root "codebase.txt"

$ExcludeDirs = @(
    "bin",
    "obj",
    ".vs",
    ".git"
)

$AllowedExtensions = @(
    ".cs", ".axaml", ".xaml",
    ".json", ".xml",
    ".md",
    ".props", ".targets", ".csproj", ".vsixmanifest", ".vsct"
)

"" | Out-File -Encoding UTF8 $Output

Get-ChildItem -Path $Root -Recurse -File |
    Where-Object {

        # exclude output file itself
        if ($_.FullName -eq $Output) { return $false }

        # exclude directories by path segment
        foreach ($dir in $ExcludeDirs) {
            if ($_.FullName -split [regex]::Escape([IO.Path]::DirectorySeparatorChar) -contains $dir) {
                return $false
            }
        }

        # extension allowlist
        return $AllowedExtensions -contains $_.Extension
    } |
    Sort-Object FullName |
    ForEach-Object {

        $relativePath = $_.FullName.Substring($Root.Path.Length).TrimStart('\')

        Add-Content -Encoding UTF8 $Output ""
        Add-Content -Encoding UTF8 $Output "===== FILE: $relativePath ====="
        Add-Content -Encoding UTF8 $Output ""

        try {
            Get-Content $_.FullName -Raw -Encoding UTF8 |
                Add-Content -Encoding UTF8 $Output
        }
        catch {
            Add-Content -Encoding UTF8 $Output "<<UNREADABLE FILE>>"
        }
    }
