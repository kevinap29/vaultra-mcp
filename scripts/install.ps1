param(
    [string]$Version = $(if ($env:VAULTRA_VERSION) { $env:VAULTRA_VERSION } else { 'latest' }),
    [string]$InstallDir = $(if ($env:VAULTRA_INSTALL_DIR) { $env:VAULTRA_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Vaultra\bin' }),
    [string]$Repo = $(if ($env:VAULTRA_REPO) { $env:VAULTRA_REPO } else { 'kevinap29/vaultra' })
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Format-RedactedUrl {
    param([string]$Url)

    if ([string]::IsNullOrWhiteSpace($Url)) {
        return ''
    }

    return ($Url -replace '[\?#].*$', '')
}

function Assert-TrustedHttpsUrl {
    param(
        [string]$Url,
        [string[]]$AllowedHosts
    )

    if ([string]::IsNullOrWhiteSpace($Url)) {
        throw 'Download URL is empty.'
    }

    $uri = $null
    if (-not [Uri]::TryCreate($Url, [UriKind]::Absolute, [ref]$uri)) {
        throw "Invalid download URL '$Url'."
    }

    if ($uri.Scheme -ne 'https') {
        throw "Untrusted URL scheme '$($uri.Scheme)' for '$Url'. HTTPS is required."
    }

    if (-not [string]::IsNullOrEmpty($uri.UserInfo)) {
        throw "Untrusted URL containing userinfo for '$Url'."
    }

    if (-not $uri.IsDefaultPort) {
        throw "Untrusted non-default port '$($uri.Port)' for '$Url'."
    }

    if ($AllowedHosts -notcontains $uri.Host.ToLowerInvariant()) {
        throw "Untrusted download host '$($uri.Host)' for '$Url'."
    }
}

function Assert-TrustedGitHubUrl {
    param([string]$Url)

    Assert-TrustedHttpsUrl -Url $Url -AllowedHosts @(
        'github.com',
        'api.github.com',
        'objects.githubusercontent.com',
        'release-assets.githubusercontent.com'
    )
}

function Assert-TrustedCdnDownloadUrl {
    param([string]$Url)

    Assert-TrustedHttpsUrl -Url $Url -AllowedHosts @(
        'objects.githubusercontent.com',
        'release-assets.githubusercontent.com',
        'github.com'
    )
}

function Resolve-GitHubToken {
    $candidates = @(
        $env:VAULTRA_GITHUB_TOKEN,
        $env:GITHUB_TOKEN,
        $env:GH_TOKEN
    )

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrEmpty($candidate)) {
            continue
        }

        if ($candidate -match '[\x00-\x1F\x7F]') {
            throw 'GitHub token contains invalid control characters.'
        }

        $trimmed = $candidate.Trim()
        if ([string]::IsNullOrEmpty($trimmed)) {
            continue
        }

        if ($trimmed -match '[^\x21-\x7E]') {
            throw 'GitHub token contains invalid whitespace or non-ASCII characters.'
        }

        return $trimmed
    }

    return $null
}

function Invoke-GitHubApiJsonGet {
    param(
        [string]$Url,
        [string]$GitHubToken,
        [string]$Repo
    )

    Assert-TrustedHttpsUrl -Url $Url -AllowedHosts @('api.github.com')

    $currentUrl = $Url
    $maxRedirects = 2
    for ($hop = 0; $hop -le $maxRedirects; $hop++) {
        $request = [System.Net.HttpWebRequest][System.Net.WebRequest]::Create($currentUrl)
        $request.Method = 'GET'
        $request.AllowAutoRedirect = $false
        $request.UserAgent = 'vaultra-installer'
        $request.Accept = 'application/vnd.github+json'
        $request.Headers['X-GitHub-Api-Version'] = '2022-11-28'
        if (-not [string]::IsNullOrEmpty($GitHubToken)) {
            $request.Headers['Authorization'] = "Bearer $GitHubToken"
        }

        $response = $null
        try {
            try {
                $response = [System.Net.HttpWebResponse]$request.GetResponse()
            }
            catch [System.Net.WebException] {
                if ($_.Exception.Response) {
                    $response = [System.Net.HttpWebResponse]$_.Exception.Response
                }
                else {
                    throw
                }
            }

            $statusCode = [int]$response.StatusCode
            if ($statusCode -in @(301, 302, 303, 307, 308)) {
                $redirectLocation = $response.Headers['Location']
                if ([string]::IsNullOrWhiteSpace($redirectLocation)) {
                    throw "GitHub API returned HTTP $statusCode without a Location header for '$currentUrl'."
                }
                Assert-TrustedHttpsUrl -Url $redirectLocation -AllowedHosts @('api.github.com')
                $currentUrl = $redirectLocation
                continue
            }
            elseif ($statusCode -eq 200) {
                $stream = $response.GetResponseStream()
                try {
                    $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)
                    try {
                        $rawJson = $reader.ReadToEnd()
                        return ($rawJson | ConvertFrom-Json)
                    }
                    finally {
                        $reader.Dispose()
                    }
                }
                finally {
                    if ($stream) { $stream.Dispose() }
                }
            }
            elseif ($statusCode -eq 404 -and [string]::IsNullOrEmpty($GitHubToken)) {
                throw "Release not found (HTTP 404) at '$currentUrl'. If '$Repo' is a private repository, set VAULTRA_GITHUB_TOKEN, GITHUB_TOKEN, or GH_TOKEN (Fine-Grained PAT with Contents: Read-only)."
            }
            elseif ($statusCode -eq 404 -and -not [string]::IsNullOrEmpty($GitHubToken)) {
                throw "Release not found (HTTP 404) at '$currentUrl'. Hint: Verify that your GitHub token has access to '$Repo' with 'Contents: Read-only' permission and that a release is published."
            }
            elseif (($statusCode -eq 401 -or $statusCode -eq 403) -and -not [string]::IsNullOrEmpty($GitHubToken)) {
                throw "GitHub API rejected authentication (HTTP $statusCode). Verify that your VAULTRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '$Repo'."
            }
            else {
                throw "Failed to fetch release metadata from '$currentUrl' (HTTP $statusCode)."
            }
        }
        finally {
            if ($response) {
                $response.Dispose()
            }
        }
    }

    throw "Exceeded maximum redirects while querying GitHub API at '$Url'."
}

function Invoke-PlainHttpsDownloadNoRedirect {
    param(
        [string]$Url,
        [string]$OutFile
    )

    Assert-TrustedCdnDownloadUrl -Url $Url

    $request = [System.Net.HttpWebRequest][System.Net.WebRequest]::Create($Url)
    $request.Method = 'GET'
    $request.AllowAutoRedirect = $false
    $request.UserAgent = 'vaultra-installer'

    $response = $null
    $redirectLocation = $null
    try {
        try {
            $response = [System.Net.HttpWebResponse]$request.GetResponse()
        }
        catch [System.Net.WebException] {
            if ($_.Exception.Response) {
                $response = [System.Net.HttpWebResponse]$_.Exception.Response
            }
            else {
                throw
            }
        }

        $statusCode = [int]$response.StatusCode
        $redactedUrl = Format-RedactedUrl -Url $Url
        if ($statusCode -in @(301, 302, 303, 307, 308)) {
            $redirectLocation = $response.Headers['Location']
            if ([string]::IsNullOrWhiteSpace($redirectLocation)) {
                throw "Download endpoint returned HTTP $statusCode without a Location header for '$redactedUrl'."
            }
            Assert-TrustedCdnDownloadUrl -Url $redirectLocation
        }
        elseif ($statusCode -eq 200) {
            $responseStream = $response.GetResponseStream()
            try {
                $fileStream = [System.IO.File]::Create($OutFile)
                try {
                    $responseStream.CopyTo($fileStream)
                }
                finally {
                    $fileStream.Dispose()
                }
            }
            finally {
                if ($responseStream) {
                    $responseStream.Dispose()
                }
            }
            return
        }
        else {
            throw "Failed to download release asset from '$redactedUrl' (HTTP $statusCode)."
        }
    }
    finally {
        if ($response) {
            $response.Dispose()
        }
    }

    if ($redirectLocation) {
        $cdnReq = [System.Net.HttpWebRequest][System.Net.WebRequest]::Create($redirectLocation)
        $cdnReq.Method = 'GET'
        $cdnReq.AllowAutoRedirect = $false
        $cdnReq.UserAgent = 'vaultra-installer'

        $cdnResp = $null
        try {
            try {
                $cdnResp = [System.Net.HttpWebResponse]$cdnReq.GetResponse()
            }
            catch [System.Net.WebException] {
                if ($_.Exception.Response) {
                    $cdnResp = [System.Net.HttpWebResponse]$_.Exception.Response
                }
                else {
                    throw
                }
            }

            $cdnStatus = [int]$cdnResp.StatusCode
            if ($cdnStatus -ne 200) {
                $redactedCdnUrl = Format-RedactedUrl -Url $redirectLocation
                throw "Failed to download release asset from CDN '$redactedCdnUrl' (HTTP $cdnStatus)."
            }

            $cdnStream = $cdnResp.GetResponseStream()
            try {
                $fileStream = [System.IO.File]::Create($OutFile)
                try {
                    $cdnStream.CopyTo($fileStream)
                }
                finally {
                    $fileStream.Dispose()
                }
            }
            finally {
                if ($cdnStream) {
                    $cdnStream.Dispose()
                }
            }
        }
        finally {
            if ($cdnResp) {
                $cdnResp.Dispose()
            }
        }
    }
}

function Invoke-GitHubReleaseAssetDownload {
    param(
        [pscustomobject]$Asset,
        [string]$OutFile,
        [string]$GitHubToken,
        [string]$Repo
    )

    if ([string]::IsNullOrEmpty($GitHubToken)) {
        $downloadUrl = $Asset.browser_download_url
        Assert-TrustedGitHubUrl -Url $downloadUrl
        Invoke-PlainHttpsDownloadNoRedirect -Url $downloadUrl -OutFile $OutFile
        return
    }

    if ([string]::IsNullOrWhiteSpace($Asset.url)) {
        throw "Release asset '$($Asset.name)' is missing an API 'url' required for authenticated download."
    }
    $assetApiUrl = $Asset.url
    Assert-TrustedHttpsUrl -Url $assetApiUrl -AllowedHosts @('api.github.com')

    $request = [System.Net.HttpWebRequest][System.Net.WebRequest]::Create($assetApiUrl)
    $request.Method = 'GET'
    $request.AllowAutoRedirect = $false
    $request.UserAgent = 'vaultra-installer'
    $request.Accept = 'application/octet-stream'
    $request.Headers['Authorization'] = "Bearer $GitHubToken"
    $request.Headers['X-GitHub-Api-Version'] = '2022-11-28'

    $response = $null
    $redirectLocation = $null
    try {
        try {
            $response = [System.Net.HttpWebResponse]$request.GetResponse()
        }
        catch [System.Net.WebException] {
            if ($_.Exception.Response) {
                $response = [System.Net.HttpWebResponse]$_.Exception.Response
            }
            else {
                throw
            }
        }

        $statusCode = [int]$response.StatusCode
        if ($statusCode -in @(301, 302, 303, 307, 308)) {
            $redirectLocation = $response.Headers['Location']
            if ([string]::IsNullOrWhiteSpace($redirectLocation)) {
                throw "GitHub API returned HTTP $statusCode without a Location header for '$assetApiUrl'."
            }
            Assert-TrustedCdnDownloadUrl -Url $redirectLocation
        }
        elseif ($statusCode -eq 200) {
            $responseStream = $response.GetResponseStream()
            try {
                $fileStream = [System.IO.File]::Create($OutFile)
                try {
                    $responseStream.CopyTo($fileStream)
                }
                finally {
                    $fileStream.Dispose()
                }
            }
            finally {
                if ($responseStream) {
                    $responseStream.Dispose()
                }
            }
        }
        elseif ($statusCode -eq 404) {
            throw "Release asset not found (HTTP 404) at '$assetApiUrl'. Hint: Verify that your GitHub token has access to '$Repo' with 'Contents: Read-only' permission and that a release is published."
        }
        elseif ($statusCode -eq 401 -or $statusCode -eq 403) {
            throw "GitHub API rejected authentication while downloading release asset (HTTP $statusCode). Verify that your VAULTRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '$Repo'."
        }
        else {
            throw "Failed to download release asset from '$assetApiUrl' (HTTP $statusCode)."
        }
    }
    finally {
        if ($response) {
            $response.Dispose()
        }
    }

    if ($redirectLocation) {
        # Strip Authorization & API headers on CDN hop
        Invoke-PlainHttpsDownloadNoRedirect -Url $redirectLocation -OutFile $OutFile
    }
}

function Get-JsonPropertyIgnoreCase {
    param(
        $Object,
        [string]$Name
    )

    if ($null -eq $Object -or $null -eq $Object.PSObject) {
        return $null
    }

    foreach ($prop in $Object.PSObject.Properties) {
        if ($prop.Name.Equals($Name, [StringComparison]::OrdinalIgnoreCase)) {
            return $prop.Value
        }
    }

    return $null
}

function Test-UnsafeArchiveEntryName {
    param([string]$EntryName)

    if ([string]::IsNullOrWhiteSpace($EntryName)) {
        return $true
    }
    if ($EntryName -match '[\x00-\x1F\x7F]') {
        return $true
    }
    if ($EntryName.StartsWith('/') -or $EntryName.StartsWith('\') -or [System.IO.Path]::IsPathRooted($EntryName)) {
        return $true
    }
    if ($EntryName.Contains(':')) {
        return $true
    }

    $segments = $EntryName -split '[/\\]'
    foreach ($seg in $segments) {
        if ($seg -eq '..') {
            return $true
        }
    }

    return $false
}

function Assert-SafeBundleInstallDir {
    param([string]$TargetDir)

    if ([string]::IsNullOrWhiteSpace($TargetDir)) {
        throw 'InstallDir cannot be empty.'
    }

    $fullDir = [System.IO.Path]::GetFullPath($TargetDir.Trim()).TrimEnd([char[]]@('\', '/'))
    $root = [System.IO.Path]::GetPathRoot($fullDir).TrimEnd([char[]]@('\', '/'))
    if ([string]::IsNullOrWhiteSpace($fullDir) -or $fullDir.Equals($root, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to install Vaultra bundle into root directory '$TargetDir'."
    }

    $windowsDir = [Environment]::GetFolderPath('Windows')
    if (-not [string]::IsNullOrWhiteSpace($windowsDir)) {
        $normWin = [System.IO.Path]::GetFullPath($windowsDir).TrimEnd([char[]]@('\', '/'))
        if ($fullDir.Equals($normWin, [StringComparison]::OrdinalIgnoreCase) -or
            $fullDir.StartsWith("$normWin\", [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to install Vaultra bundle into Windows system directory '$TargetDir'."
        }
    }

    $protectedExact = @(
        [Environment]::GetFolderPath('System'),
        [Environment]::GetFolderPath('SystemX86'),
        [Environment]::GetFolderPath('ProgramFiles'),
        [Environment]::GetFolderPath('ProgramFilesX86'),
        [Environment]::GetFolderPath('CommonApplicationData'),
        [Environment]::GetFolderPath('UserProfile'),
        [Environment]::GetFolderPath('LocalApplicationData'),
        [Environment]::GetFolderPath('ApplicationData'),
        [Environment]::GetFolderPath('Desktop'),
        [Environment]::GetFolderPath('MyDocuments')
    )
    foreach ($protected in $protectedExact) {
        if ([string]::IsNullOrWhiteSpace($protected)) { continue }
        $normProtected = [System.IO.Path]::GetFullPath($protected).TrimEnd([char[]]@('\', '/'))
        if ($fullDir.Equals($normProtected, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to install Vaultra bundle into protected directory '$TargetDir'. Use a dedicated subdirectory such as '$env:LOCALAPPDATA\Vaultra\bin'."
        }
    }
}

function Expand-VaultraBundleZipSafe {
    param(
        [string]$ZipPath,
        [string]$DestinationDir
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $maxEntries = 1000
    $maxExtractedBytes = [int64](500L * 1024L * 1024L)
    $manifestFileName = '.vaultra-bundle-manifest.json'

    New-Item -ItemType Directory -Force -Path $DestinationDir | Out-Null
    $fullDestRoot = [System.IO.Path]::GetFullPath($DestinationDir)
    $fullDestRootWithSep = if ($fullDestRoot.EndsWith('\')) { $fullDestRoot } else { "$fullDestRoot\" }

    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        if ($archive.Entries.Count -eq 0) {
            throw 'Bundle archive is empty.'
        }
        if ($archive.Entries.Count -gt $maxEntries) {
            throw "Bundle archive rejected: entry count ($($archive.Entries.Count)) exceeds limit ($maxEntries)."
        }

        $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        $fileEntries = New-Object System.Collections.Generic.List[object]
        $hasCliExe = $false
        $hasMigrations = $false
        $declaredBytes = [int64]0

        foreach ($entry in $archive.Entries) {
            if (Test-UnsafeArchiveEntryName -EntryName $entry.FullName) {
                throw "Bundle archive rejected by Zip-Slip guard: unsafe entry '$($entry.FullName)'."
            }

            $unixMode = (([int64]$entry.ExternalAttributes) -shr 16) -band 0xF000
            if ($unixMode -eq 0xA000) {
                throw "Bundle archive rejected: symbolic link entry '$($entry.FullName)' is not permitted."
            }

            $isDir = $entry.FullName.EndsWith('/') -or $entry.FullName.EndsWith('\')
            $normalized = $entry.FullName.Replace('\', '/')
            while ($normalized.StartsWith('./', [StringComparison]::Ordinal)) {
                $normalized = $normalized.Substring(2)
            }
            $normalized = $normalized.TrimEnd('/')

            if ([string]::IsNullOrWhiteSpace($normalized) -or $normalized -eq '.') {
                if ($isDir) { continue }
                throw "Bundle archive rejected: invalid entry '$($entry.FullName)'."
            }

            $firstSeg = ($normalized -split '/')[0]
            if ($normalized.Equals($manifestFileName, [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.old-', [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.staging-', [StringComparison]::OrdinalIgnoreCase)) {
                throw "Bundle archive rejected: reserved entry '$($entry.FullName)'."
            }

            foreach ($seg in ($normalized -split '/')) {
                if ([string]::IsNullOrEmpty($seg) -or $seg -eq '.' -or $seg -eq '..') {
                    throw "Bundle archive rejected: invalid path segment in '$($entry.FullName)'."
                }
            }

            if ($isDir) {
                if ($normalized.Equals('vaultra.exe', [StringComparison]::OrdinalIgnoreCase)) {
                    throw "Bundle archive entry '$($entry.FullName)' is a directory, expected executable."
                }
                continue
            }

            if (-not $seen.Add($normalized)) {
                throw "Bundle archive contains duplicate entry '$normalized'."
            }

            if ($entry.Length -lt 0 -or ($declaredBytes + $entry.Length) -gt $maxExtractedBytes) {
                throw "Bundle archive rejected: uncompressed size exceeds limit ($maxExtractedBytes bytes)."
            }
            $declaredBytes += $entry.Length

            if ($normalized.Equals('vaultra.exe', [StringComparison]::OrdinalIgnoreCase)) {
                $hasCliExe = $true
            }
            elseif ($normalized -match '^db/migrations/[^/]+\.sql$') {
                $hasMigrations = $true
            }

            $fileEntries.Add([PSCustomObject]@{
                Entry      = $entry
                Normalized = $normalized
            }) | Out-Null
        }

        if (-not $hasCliExe) {
            throw "Extracted bundle archive did not contain required 'vaultra.exe'."
        }
        if (-not $hasMigrations) {
            throw "Extracted bundle archive did not contain required 'db/migrations/*.sql' files."
        }

        $totalWritten = [int64]0
        $manifestFiles = New-Object System.Collections.Generic.List[string]
        $buffer = New-Object byte[] 81920

        foreach ($item in $fileEntries) {
            $relOs = $item.Normalized.Replace('/', '\')
            $destPath = [System.IO.Path]::GetFullPath((Join-Path $fullDestRoot $relOs))
            if (-not $destPath.StartsWith($fullDestRootWithSep, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Bundle archive rejected by Zip-Slip guard: '$($item.Normalized)' escapes staging directory."
            }

            $parentDir = [System.IO.Path]::GetDirectoryName($destPath)
            if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
                New-Item -ItemType Directory -Force -Path $parentDir | Out-Null
            }

            $inStream = $item.Entry.Open()
            try {
                $outStream = [System.IO.File]::Create($destPath)
                try {
                    while ($true) {
                        $read = $inStream.Read($buffer, 0, $buffer.Length)
                        if ($read -le 0) { break }
                        $totalWritten += $read
                        if ($totalWritten -gt $maxExtractedBytes) {
                            throw "Bundle archive rejected: extracted bytes exceeded limit ($maxExtractedBytes bytes)."
                        }
                        $outStream.Write($buffer, 0, $read)
                    }
                }
                finally {
                    $outStream.Dispose()
                }
            }
            finally {
                $inStream.Dispose()
            }

            $manifestFiles.Add($item.Normalized) | Out-Null
        }

        $sortedFiles = @($manifestFiles | Sort-Object)
        $manifestObj = [ordered]@{
            schemaVersion = 1
            files         = $sortedFiles
        }
        $manifestJson = $manifestObj | ConvertTo-Json -Depth 4
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        [System.IO.File]::WriteAllText((Join-Path $fullDestRoot $manifestFileName), $manifestJson, $utf8NoBom)

        return $sortedFiles
    }
    finally {
        $archive.Dispose()
    }
}

function Read-VaultraBundleManifestFiles {
    param([string]$ManifestPath)

    if (-not (Test-Path $ManifestPath)) {
        return @()
    }

    try {
        $raw = Get-Content -Path $ManifestPath -Raw -Encoding UTF8
        $obj = $raw | ConvertFrom-Json
        $filesProp = Get-JsonPropertyIgnoreCase -Object $obj -Name 'files'
        if ($null -eq $filesProp) {
            return @()
        }

        $manifestFileName = '.vaultra-bundle-manifest.json'
        $valid = New-Object System.Collections.Generic.List[string]
        foreach ($entry in @($filesProp)) {
            if ($null -eq $entry) { continue }
            $str = $entry.ToString().Trim()
            if (Test-UnsafeArchiveEntryName -EntryName $str) { continue }
            $norm = $str.Replace('\', '/')
            while ($norm.StartsWith('./', [StringComparison]::Ordinal)) {
                $norm = $norm.Substring(2)
            }
            $norm = $norm.TrimEnd('/')
            if ([string]::IsNullOrWhiteSpace($norm)) { continue }

            $segments = $norm -split '/'
            $badSegment = $false
            foreach ($seg in $segments) {
                if ([string]::IsNullOrEmpty($seg) -or $seg -eq '.' -or $seg -eq '..') {
                    $badSegment = $true
                    break
                }
            }
            if ($badSegment) { continue }

            $firstSeg = $segments[0]
            if ($norm.Equals($manifestFileName, [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.old-', [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.staging-', [StringComparison]::OrdinalIgnoreCase)) {
                continue
            }

            $valid.Add($norm) | Out-Null
        }
        return $valid.ToArray()
    }
    catch {
        return @()
    }
}

function Remove-DirectoryNoFollow {
    param([string]$Path)

    if ([string]::IsNullOrWhiteSpace($Path) -or (-not [System.IO.Directory]::Exists($Path))) {
        return
    }

    try {
        $rootAttrs = [System.IO.File]::GetAttributes($Path)
        if (($rootAttrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            [System.IO.Directory]::Delete($Path, $false)
            return
        }

        $stack = New-Object System.Collections.Generic.Stack[string]
        $dirsToRemove = New-Object System.Collections.Generic.List[string]
        $stack.Push($Path)

        while ($stack.Count -gt 0) {
            $current = $stack.Pop()
            $dirsToRemove.Add($current) | Out-Null

            $entries = $null
            try {
                $entries = [System.IO.Directory]::GetFileSystemEntries($current)
            }
            catch {
                continue
            }

            foreach ($entry in $entries) {
                try {
                    $attrs = [System.IO.File]::GetAttributes($entry)
                    $isDir = (($attrs -band [System.IO.FileAttributes]::Directory) -ne 0)
                    $isReparse = (($attrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)

                    if ($isDir) {
                        if ($isReparse) {
                            [System.IO.Directory]::Delete($entry, $false)
                        }
                        else {
                            $stack.Push($entry)
                        }
                    }
                    else {
                        if ((-not $isReparse) -and (($attrs -band [System.IO.FileAttributes]::ReadOnly) -ne 0)) {
                            [System.IO.File]::SetAttributes($entry, ($attrs -band (-bnot [System.IO.FileAttributes]::ReadOnly)))
                        }
                        [System.IO.File]::Delete($entry)
                    }
                }
                catch { }
            }
        }

        for ($i = $dirsToRemove.Count - 1; $i -ge 0; $i--) {
            try {
                if ([System.IO.Directory]::Exists($dirsToRemove[$i])) {
                    [System.IO.Directory]::Delete($dirsToRemove[$i], $false)
                }
            }
            catch { }
        }
    }
    catch { }
}

function Remove-EmptyParentDirectories {
    param(
        [string]$RootDir,
        [string[]]$RelativePaths
    )

    if ([string]::IsNullOrWhiteSpace($RootDir) -or $null -eq $RelativePaths -or $RelativePaths.Count -eq 0) {
        return
    }

    $fullRoot = [System.IO.Path]::GetFullPath($RootDir).TrimEnd([char[]]@('\', '/'))
    $fullRootWithSep = "$fullRoot\"
    $candidateDirs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

    foreach ($rel in $RelativePaths) {
        if ([string]::IsNullOrWhiteSpace($rel)) { continue }
        $fullFile = [System.IO.Path]::GetFullPath((Join-Path $fullRoot ($rel.Replace('/', '\'))))
        $dir = [System.IO.Path]::GetDirectoryName($fullFile)
        while (-not [string]::IsNullOrWhiteSpace($dir) -and
               $dir.StartsWith($fullRootWithSep, [StringComparison]::OrdinalIgnoreCase)) {
            $null = $candidateDirs.Add($dir)
            $dir = [System.IO.Path]::GetDirectoryName($dir)
        }
    }

    $orderedDirs = @($candidateDirs | Sort-Object -Property Length -Descending)
    foreach ($dir in $orderedDirs) {
        try {
            if ([System.IO.Directory]::Exists($dir)) {
                $attrs = [System.IO.File]::GetAttributes($dir)
                if (($attrs -band [System.IO.FileAttributes]::ReparsePoint) -eq 0 -and
                    [System.IO.Directory]::GetFileSystemEntries($dir).Length -eq 0) {
                    [System.IO.Directory]::Delete($dir, $false)
                }
            }
        }
        catch { }
    }
}

function Invoke-AtomicBundleSwap {
    param(
        [string]$StagedDir,
        [string]$TargetDir,
        [string[]]$NewManifestFiles
    )

    Assert-SafeBundleInstallDir -TargetDir $TargetDir
    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

    $manifestFileName = '.vaultra-bundle-manifest.json'
    $fullTarget = [System.IO.Path]::GetFullPath($TargetDir)
    $fullTargetWithSep = if ($fullTarget.EndsWith('\')) { $fullTarget } else { "$fullTarget\" }

    foreach ($stalePattern in @('vaultra.exe.old', 'vaultra.exe.*.old')) {
        Get-ChildItem -Path $fullTarget -Filter $stalePattern -File -ErrorAction SilentlyContinue | ForEach-Object {
            try { Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
    foreach ($dirPattern in @('.old-*', '.staging-*')) {
        Get-ChildItem -Path $fullTarget -Filter $dirPattern -Directory -Force -ErrorAction SilentlyContinue | ForEach-Object {
            Remove-DirectoryNoFollow -Path $_.FullName
        }
    }

    $swapId = [Guid]::NewGuid().ToString('N').Substring(0, 12)
    $localStagingDir = Join-Path $fullTarget ".staging-$swapId"
    $backupDir = Join-Path $fullTarget ".old-$swapId"
    New-Item -ItemType Directory -Force -Path $localStagingDir | Out-Null
    New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

    $movedToBackup = New-Object System.Collections.Generic.List[string]
    $movedToTarget = New-Object System.Collections.Generic.List[string]
    $swapped = $false

    try {
        $stagedEntries = @($NewManifestFiles) + @($manifestFileName)
        foreach ($rel in $stagedEntries) {
            $relOs = $rel.Replace('/', '\')
            $src = Join-Path $StagedDir $relOs
            $dst = Join-Path $localStagingDir $relOs
            $dstParent = [System.IO.Path]::GetDirectoryName($dst)
            if (-not [string]::IsNullOrWhiteSpace($dstParent)) {
                New-Item -ItemType Directory -Force -Path $dstParent | Out-Null
            }
            [System.IO.File]::Copy($src, $dst, $true)
        }

        $owned = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        $null = $owned.Add('vaultra.exe')
        $null = $owned.Add($manifestFileName)

        $prevManifestFiles = Read-VaultraBundleManifestFiles -ManifestPath (Join-Path $fullTarget $manifestFileName)
        foreach ($rel in $prevManifestFiles) { $null = $owned.Add($rel) }
        foreach ($rel in $NewManifestFiles) { $null = $owned.Add($rel) }

        foreach ($rel in $owned) {
            $relOs = $rel.Replace('/', '\')
            $targetFile = [System.IO.Path]::GetFullPath((Join-Path $fullTarget $relOs))
            if (-not $targetFile.StartsWith($fullTargetWithSep, [StringComparison]::OrdinalIgnoreCase)) { continue }
            if (-not [System.IO.File]::Exists($targetFile)) { continue }

            $backupFile = [System.IO.Path]::GetFullPath((Join-Path $backupDir $relOs))
            $backupParent = [System.IO.Path]::GetDirectoryName($backupFile)
            if (-not [string]::IsNullOrWhiteSpace($backupParent)) {
                New-Item -ItemType Directory -Force -Path $backupParent | Out-Null
            }

            [System.IO.File]::Move($targetFile, $backupFile)
            $movedToBackup.Add($rel) | Out-Null
        }

        foreach ($rel in $stagedEntries) {
            $relOs = $rel.Replace('/', '\')
            $stagedFile = [System.IO.Path]::GetFullPath((Join-Path $localStagingDir $relOs))
            $targetFile = [System.IO.Path]::GetFullPath((Join-Path $fullTarget $relOs))
            $targetParent = [System.IO.Path]::GetDirectoryName($targetFile)
            if (-not [string]::IsNullOrWhiteSpace($targetParent)) {
                New-Item -ItemType Directory -Force -Path $targetParent | Out-Null
            }

            [System.IO.File]::Move($stagedFile, $targetFile)
            $movedToTarget.Add($rel) | Out-Null
        }

        Remove-EmptyParentDirectories -RootDir $fullTarget -RelativePaths $movedToBackup.ToArray()
        $swapped = $true
    }
    catch {
        for ($i = $movedToTarget.Count - 1; $i -ge 0; $i--) {
            $relOs = $movedToTarget[$i].Replace('/', '\')
            $targetFile = Join-Path $fullTarget $relOs
            $stagedFile = Join-Path $localStagingDir $relOs
            try {
                if ([System.IO.File]::Exists($targetFile)) {
                    $sp = [System.IO.Path]::GetDirectoryName($stagedFile)
                    if (-not [string]::IsNullOrWhiteSpace($sp)) { New-Item -ItemType Directory -Force -Path $sp | Out-Null }
                    [System.IO.File]::Move($targetFile, $stagedFile)
                }
            }
            catch {
                try { if ([System.IO.File]::Exists($targetFile)) { [System.IO.File]::Delete($targetFile) } } catch { }
            }
        }

        for ($i = $movedToBackup.Count - 1; $i -ge 0; $i--) {
            $relOs = $movedToBackup[$i].Replace('/', '\')
            $backupFile = Join-Path $backupDir $relOs
            $targetFile = Join-Path $fullTarget $relOs
            try {
                if ([System.IO.File]::Exists($backupFile)) {
                    $tp = [System.IO.Path]::GetDirectoryName($targetFile)
                    if (-not [string]::IsNullOrWhiteSpace($tp)) { New-Item -ItemType Directory -Force -Path $tp | Out-Null }
                    [System.IO.File]::Move($backupFile, $targetFile)
                }
            }
            catch { }
        }

        Remove-EmptyParentDirectories -RootDir $fullTarget -RelativePaths $movedToTarget.ToArray()
        throw "Atomic bundle swap into '$fullTarget' failed and was rolled back: $($_.Exception.Message)"
    }
    finally {
        Remove-DirectoryNoFollow -Path $localStagingDir
        if ($swapped) {
            Remove-DirectoryNoFollow -Path $backupDir
        }
        else {
            try {
                if ([System.IO.Directory]::Exists($backupDir) -and
                    [System.IO.Directory]::GetFileSystemEntries($backupDir).Length -eq 0) {
                    [System.IO.Directory]::Delete($backupDir, $false)
                }
            }
            catch { }
        }
    }
}

$githubToken = Resolve-GitHubToken

$apiUrl = if ([string]::IsNullOrWhiteSpace($Version) -or $Version -eq 'latest') {
    "https://api.github.com/repos/$Repo/releases/latest"
}
else {
    "https://api.github.com/repos/$Repo/releases/tags/$Version"
}

Write-Host "Fetching release metadata from $apiUrl ..." -ForegroundColor Cyan
$release = Invoke-GitHubApiJsonGet -Url $apiUrl -GitHubToken $githubToken -Repo $Repo

$tagName = $release.tag_name
if ([string]::IsNullOrWhiteSpace($tagName)) {
    throw "Could not determine release tag from $apiUrl."
}

$assetName = "vaultra-$tagName-win-x64.zip"
$sumsName = 'SHA256SUMS.txt'

$zipAsset = $release.assets | Where-Object { $_.name -eq $assetName } | Select-Object -First 1
$sumsAsset = $release.assets | Where-Object { $_.name -eq $sumsName } | Select-Object -First 1

if (-not $zipAsset) {
    throw "Release '$tagName' does not contain asset '$assetName'."
}
if (-not $sumsAsset) {
    throw "Release '$tagName' does not contain asset '$sumsName'."
}

$tempDir = Join-Path $env:TEMP ("vaultra-install-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

try {
    $zipPath = Join-Path $tempDir $assetName
    $sumsPath = Join-Path $tempDir $sumsName
    $stageDir = Join-Path $tempDir 'stage'

    Write-Host "Downloading $assetName ($tagName)..." -ForegroundColor Cyan
    Invoke-GitHubReleaseAssetDownload -Asset $zipAsset -OutFile $zipPath -GitHubToken $githubToken -Repo $Repo
    Invoke-GitHubReleaseAssetDownload -Asset $sumsAsset -OutFile $sumsPath -GitHubToken $githubToken -Repo $Repo

    $sumsContent = Get-Content -Path $sumsPath
    $escapedAsset = [regex]::Escape($assetName)
    $expectedHash = $null
    foreach ($line in $sumsContent) {
        if ($line -match "^\s*([0-9a-fA-F]{64})\s+[\*\./]*$escapedAsset\s*$") {
            $expectedHash = $Matches[1].ToLowerInvariant()
            break
        }
    }

    if ([string]::IsNullOrWhiteSpace($expectedHash)) {
        throw "SHA-256 checksum for '$assetName' was not found in '$sumsName'."
    }

    $actualHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "SHA-256 verification failed for '$assetName'! Expected '$expectedHash', got '$actualHash'."
    }
    Write-Host "SHA-256 verified: $actualHash" -ForegroundColor Green

    $targetExe = Join-Path $InstallDir 'vaultra.exe'
    $manifestFiles = Expand-VaultraBundleZipSafe -ZipPath $zipPath -DestinationDir $stageDir
    Invoke-AtomicBundleSwap -StagedDir $stageDir -TargetDir $InstallDir -NewManifestFiles $manifestFiles

    $normalizedDir = $InstallDir.TrimEnd('\')
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    $userEntries = @()
    if (-not [string]::IsNullOrWhiteSpace($userPath)) {
        $userEntries = $userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    }

    $inUserPath = $false
    foreach ($entry in $userEntries) {
        if ($entry.TrimEnd('\').Equals($normalizedDir, [StringComparison]::OrdinalIgnoreCase)) {
            $inUserPath = $true
            break
        }
    }

    if (-not $inUserPath) {
        $newUserPath = if ($userEntries.Count -gt 0) { ($userEntries + $InstallDir) -join ';' } else { $InstallDir }
        [Environment]::SetEnvironmentVariable('Path', $newUserPath, 'User')
        Write-Host "Added '$InstallDir' to User PATH." -ForegroundColor Green
    }

    $sessionEntries = ($env:Path -split ';') | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    $inSessionPath = $false
    foreach ($entry in $sessionEntries) {
        if ($entry.TrimEnd('\').Equals($normalizedDir, [StringComparison]::OrdinalIgnoreCase)) {
            $inSessionPath = $true
            break
        }
    }

    if (-not $inSessionPath) {
        $env:Path = "$InstallDir;$env:Path"
    }

    Write-Host ''
    Write-Host "Installed Vaultra $tagName to $targetExe" -ForegroundColor Green
    Write-Host "Migrations installed to $(Join-Path $InstallDir 'db\migrations')" -ForegroundColor Green
    Write-Host 'Next steps:' -ForegroundColor Cyan
    Write-Host '  vaultra --version'
    Write-Host '  vaultra init'
    Write-Host '  vaultra doctor'
    Write-Host '  vaultra update'
}
finally {
    Remove-DirectoryNoFollow -Path $tempDir
}
