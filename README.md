# Branch Queue Management API

Minimal PostgreSQL-backed API for branch queue operations: customer queue, staff queue, and station overview.

## Quick start

```powershell
# Copy environment file template

Copy-Item "C:\Users\Thanasak Srisaeng\RiderProjects\BranchQueueManagement\.env.example" "C:\Users\Thanasak Srisaeng\RiderProjects\BranchQueueManagement\.env"
```

```powershell
# Run the API

dotnet run --project "C:\Users\Thanasak Srisaeng\RiderProjects\BranchQueueManagement\BranchQueueManagement\BranchQueueManagement.csproj"
```

```powershell
# Smoke test (connects to PostgreSQL and checks seed data)

dotnet run --project "C:\Users\Thanasak Srisaeng\RiderProjects\BranchQueueManagement\BranchQueueManagement\BranchQueueManagement.csproj" -- --smoke
```

## Core endpoints

- `GET /health`
- `GET /api/branches`
- `GET /api/branches/{branchId}/customers?status=WaitingConsult`
- `POST /api/branches/{branchId}/customers/checkin`
- `POST /api/branches/{branchId}/customers/{customerId}/status`
- `POST /api/branches/{branchId}/customers/{customerId}/note`
- `POST /api/branches/{branchId}/customers/{customerId}/flag`
- `POST /api/branches/{branchId}/customers/{customerId}/noshow`
- `POST /api/branches/{branchId}/customers/{customerId}/handoff`
- `GET /api/branches/{branchId}/staff`
- `POST /api/branches/{branchId}/staff/{staffId}/availability`
- `GET /api/branches/{branchId}/staff-queue?role=Doctor`
- `GET /api/branches/{branchId}/stations`

## Example usage

```powershell
# Find branch id

$branches = Invoke-RestMethod http://localhost:5000/api/branches
$branchId = $branches[0].id
```

```powershell
# Check in a customer

Invoke-RestMethod -Method Post -Uri "http://localhost:5000/api/branches/$branchId/customers/checkin" -Body (@{
    name = "Alex"
    priority = "High"
    isVip = $true
    isLate = $false
    note = "Consult for procedure"
} | ConvertTo-Json) -ContentType "application/json"
```

```powershell
# View staff queue for doctors

Invoke-RestMethod "http://localhost:5000/api/branches/$branchId/staff-queue?role=Doctor"
```

```powershell
# Station overview

Invoke-RestMethod "http://localhost:5000/api/branches/$branchId/stations"
```

## Environment variables

Provide one of the following options in `.env` or OS env vars.

Option A: single connection string

- `DB_CONNECTION_STRING`: full PostgreSQL connection string.

Option B: individual settings (used when `DB_CONNECTION_STRING` is empty)

- `DB_HOST`
- `DB_PORT` (defaults to `5432`)
- `DB_NAME`
- `DB_USER`
- `DB_PASSWORD`
- `DB_SSLMODE` (defaults to `Prefer`)

## Notes

- All data is stored in PostgreSQL and seeded on first run.
- Environment variables are loaded from `.env` if present.
- Statuses and roles are defined in `Program.cs` and can be adjusted easily.

