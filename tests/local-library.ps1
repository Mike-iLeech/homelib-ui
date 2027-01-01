#requires -Version 7.2
param(
    [Parameter(Mandatory)][uri]$Server,
    [Parameter(Mandatory)][string]$Inpx,
    [Parameter(Mandatory)][string[]]$BookUid
)
$ErrorActionPreference = 'Stop'
$base = $Server.AbsoluteUri.TrimEnd('/')
$index = Invoke-WebRequest "$base/api/library/inpx" -Method Post -NoProxy
if ((Get-FileHash -InputStream $index.RawContentStream).Hash -ne (Get-FileHash -LiteralPath $Inpx).Hash) {
    throw 'SPA received a different index'
}

foreach ($uid in $BookUid) {
    $book = Invoke-RestMethod "$base/api/book/$uid" -NoProxy
    if ($book.archive -notmatch '^[^/\\:]+\.zip$') { throw 'Expected an archive name' }
    $path = Join-Path (Split-Path -LiteralPath $Inpx) $book.archive
    $archive = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $entry = $archive.GetEntry("$($book.file).$($book.ext)").Open()
        try { $expected = (Get-FileHash -InputStream $entry).Hash }
        finally { $entry.Dispose() }
    } finally { $archive.Dispose() }

    $body = @{ archiveFile = $book.archive; file = $book.file; ext = $book.ext } | ConvertTo-Json
    $spa = Invoke-WebRequest "$base/api/library/download" -Method Post -ContentType application/json -Body $body -NoProxy
    $raw = Invoke-WebRequest "$base/download/$uid" -NoProxy
    foreach ($result in $spa, $raw) {
        if ((Get-FileHash -InputStream $result.RawContentStream).Hash -ne $expected) { throw "Wrong FB2 for $uid" }
    }

    $zip = Invoke-WebRequest "$base/download/$uid.zip" -NoProxy
    $single = [IO.Compression.ZipArchive]::new($zip.RawContentStream)
    try {
        if ($single.Entries.Count -ne 1 -or $single.Entries[0].Name -notlike '*.fb2') { throw 'Expected one FB2' }
        $entry = $single.Entries[0].Open()
        try {
            if ((Get-FileHash -InputStream $entry).Hash -ne $expected) { throw "Wrong zipped FB2 for $uid" }
        } finally { $entry.Dispose() }
    } finally { $single.Dispose() }
    "PASS $uid $expected"
}
