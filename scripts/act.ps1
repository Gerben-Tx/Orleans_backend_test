[CmdletBinding()]
param(
    [ValidateSet("push", "pull_request")]
    [string]$Event = "push",
    [string]$Job
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Push-Location $repositoryRoot
try {
    if (-not (Get-Command act -ErrorAction SilentlyContinue)) {
        throw "nektos/act is not installed or not on PATH. Install it with: winget install nektos.act"
    }

    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw "Docker CLI is not installed. Install Docker Desktop and enable Linux containers."
    }

    & docker info *> $null
    if ($LASTEXITCODE -ne 0) {
        throw "Docker is not running. Start Docker Desktop with the Linux container engine, then rerun this script."
    }

    & act $Event `
        --workflows .github/workflows/build-and-test.yml `
        --concurrent-jobs 1 `
        --matrix os:ubuntu-latest `
        --job $Job

    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}
