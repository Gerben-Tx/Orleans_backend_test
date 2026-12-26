# Local GitHub Actions runs

Use [nektos/act](https://github.com/nektos/act) to run the Ubuntu entries of `build-and-test` and `integration-test` locally before pushing. The runner executes the workflow in Docker, including Godot, the Azurite service container, the Orleans silo, SignalR, and the integration tests. The local run skips uploading and publishing CI coverage artifacts.

## Prerequisites

- Docker Desktop running with Linux containers enabled
- PowerShell 7 or Windows PowerShell
- `act` installed and available on `PATH`

Install `act` on Windows with:

```powershell
winget install nektos.act
```

## Run the workflow

From the repository root:

```powershell
./scripts/act.ps1
```

To simulate a pull request event:

```powershell
./scripts/act.ps1 -Event pull_request
```

The script selects the Ubuntu matrix entry because the full-stack Godot integration setup runs on Ubuntu in GitHub Actions. `.actrc` maps that runner to a Linux container image. Act downloads the image and workflow dependencies on the first run.
