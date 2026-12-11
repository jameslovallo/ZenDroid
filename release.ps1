$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot

try {
    $projectPath = Join-Path $PSScriptRoot 'src\ZenDroid\ZenDroid.csproj'
    [xml]$project = Get-Content -LiteralPath $projectPath
    $version = [string]$project.Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') {
        throw "The project version '$version' is not a valid major.minor.patch version."
    }

    foreach ($runtime in @('win-x64', 'win-arm64')) {
        $exe = Join-Path $PSScriptRoot "dist\$runtime\ZenDroid.exe"
        if (-not (Test-Path -LiteralPath $exe)) {
            throw "Published executable not found: $exe"
        }
    }

    $changes = git status --porcelain
    if ($LASTEXITCODE -ne 0) { throw 'Unable to read the Git working tree status.' }
    if ($changes) { throw 'Commit all changes before creating a release tag.' }

    git remote get-url origin | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'A Git remote named origin is required to publish a release.' }

    $tag = "v$version"
    git ls-remote --exit-code --tags origin "refs/tags/$tag" | Out-Null
    $remoteTagExitCode = $LASTEXITCODE
    if ($remoteTagExitCode -eq 0) { throw "Release tag $tag already exists on origin." }
    if ($remoteTagExitCode -ne 2) { throw "Unable to check whether release tag $tag exists on origin." }

    $head = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Unable to read the current Git commit.' }
    $localTags = @(git tag --list $tag)
    if ($LASTEXITCODE -ne 0) { throw "Unable to check local release tag $tag." }

    if ($localTags.Count -gt 0) {
        $tagCommit = git rev-list -n 1 $tag
        if ($LASTEXITCODE -ne 0) { throw "Unable to read local release tag $tag." }
        if ($tagCommit -ne $head) { throw "Local release tag $tag does not point to the current commit." }
    }
    else {
        git tag -a $tag -m "Release $version"
        if ($LASTEXITCODE -ne 0) { throw "Unable to create release tag $tag." }
    }

    git push origin "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) { throw "Unable to push release tag $tag to origin." }

    Write-Host "Pushed $tag. GitHub Actions will build, sign, and attach the release executables."
}
finally {
    Pop-Location
}