// Branch Queue Management - Minimal API

using Npgsql;

var env = EnvLoader.LoadFromFile(".env");
var settings = AppSettings.FromEnvironment(env);

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<PgRepository>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var repo = scope.ServiceProvider.GetRequiredService<PgRepository>();
    await repo.EnsureCreatedAndSeedAsync(app.Lifetime.ApplicationStopping);
}

if (args.Any(a => a.Equals("--smoke", StringComparison.OrdinalIgnoreCase)))
{
    await Smoke.RunAsync(app.Services);
    return;
}

app.MapGet("/", () => Results.Ok(new ApiInfo("Branch Queue Management API", "0.2")));
app.MapGet("/health", () => Results.Ok(new HealthStatus("ok", DateTimeOffset.UtcNow)));

var api = app.MapGroup("/api");
var branches = api.MapGroup("/branches");

branches.MapGet("", async (PgRepository repo, CancellationToken ct) =>
{
    var items = await repo.GetBranchesAsync(ct);
    return Results.Ok(items);
});

branches.MapGet("/{branchId:guid}/customers", async (Guid branchId, string? status, PgRepository repo, CancellationToken ct) =>
{
    var branch = await repo.GetBranchStateAsync(branchId, ct);
    if (branch is null)
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var now = DateTimeOffset.UtcNow;
    var statusFilter = QueueLogic.TryParseStatus(status);

    var items = branch.Customers
        .Where(c => statusFilter is null || c.Status == statusFilter.Value)
        .Select(c => QueueLogic.ToCustomerSummary(c, branch.Staff, now))
        .OrderByDescending(c => c.IsVip)
        .ThenByDescending(c => c.Priority)
        .ThenBy(c => c.CheckInAt)
        .ToList();

    return Results.Ok(items);
});

branches.MapPost("/{branchId:guid}/customers/checkin", async (Guid branchId, CheckInRequest request, PgRepository repo, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Name))
    {
        return Results.BadRequest(new ErrorResponse("name_required"));
    }

    var customer = await repo.CheckInCustomerAsync(branchId, request, ct);
    if (customer is null)
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    return Results.Created($"/api/branches/{branchId}/customers/{customer.Id}", customer);
});

branches.MapPost("/{branchId:guid}/customers/{customerId:guid}/status", async (Guid branchId, Guid customerId, UpdateStatusRequest request, PgRepository repo, CancellationToken ct) =>
{
    if (!await repo.BranchExistsAsync(branchId, ct))
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var customer = await repo.UpdateCustomerStatusAsync(branchId, customerId, request, ct);
    return customer is null
        ? Results.NotFound(new ErrorResponse("customer_not_found"))
        : Results.Ok(customer);
});

branches.MapPost("/{branchId:guid}/customers/{customerId:guid}/note", async (Guid branchId, Guid customerId, NoteRequest request, PgRepository repo, CancellationToken ct) =>
{
    if (!await repo.BranchExistsAsync(branchId, ct))
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var customer = await repo.UpdateCustomerNoteAsync(branchId, customerId, request, ct);
    return customer is null
        ? Results.NotFound(new ErrorResponse("customer_not_found"))
        : Results.Ok(customer);
});

branches.MapPost("/{branchId:guid}/customers/{customerId:guid}/flag", async (Guid branchId, Guid customerId, FlagRequest request, PgRepository repo, CancellationToken ct) =>
{
    if (!await repo.BranchExistsAsync(branchId, ct))
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var customer = await repo.UpdateCustomerFlagAsync(branchId, customerId, request, ct);
    return customer is null
        ? Results.NotFound(new ErrorResponse("customer_not_found"))
        : Results.Ok(customer);
});

branches.MapPost("/{branchId:guid}/customers/{customerId:guid}/noshow", async (Guid branchId, Guid customerId, PgRepository repo, CancellationToken ct) =>
{
    if (!await repo.BranchExistsAsync(branchId, ct))
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var customer = await repo.MarkNoShowAsync(branchId, customerId, ct);
    return customer is null
        ? Results.NotFound(new ErrorResponse("customer_not_found"))
        : Results.Ok(customer);
});

branches.MapPost("/{branchId:guid}/customers/{customerId:guid}/handoff", async (Guid branchId, Guid customerId, HandoffRequest request, PgRepository repo, CancellationToken ct) =>
{
    if (!await repo.BranchExistsAsync(branchId, ct))
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var customer = await repo.HandoffCustomerAsync(branchId, customerId, request, ct);
    return customer is null
        ? Results.NotFound(new ErrorResponse("customer_not_found"))
        : Results.Ok(customer);
});

branches.MapGet("/{branchId:guid}/staff", async (Guid branchId, PgRepository repo, CancellationToken ct) =>
{
    var branch = await repo.GetBranchStateAsync(branchId, ct);
    if (branch is null)
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    return Results.Ok(branch.Staff.Select(QueueLogic.ToStaffSummary).ToList());
});

branches.MapPost("/{branchId:guid}/staff/{staffId:guid}/availability", async (Guid branchId, Guid staffId, AvailabilityRequest request, PgRepository repo, CancellationToken ct) =>
{
    if (!await repo.BranchExistsAsync(branchId, ct))
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var staff = await repo.UpdateStaffAvailabilityAsync(branchId, staffId, request, ct);
    return staff is null
        ? Results.NotFound(new ErrorResponse("staff_not_found"))
        : Results.Ok(staff);
});

branches.MapGet("/{branchId:guid}/staff-queue", async (Guid branchId, string? role, PgRepository repo, CancellationToken ct) =>
{
    var branch = await repo.GetBranchStateAsync(branchId, ct);
    if (branch is null)
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var roleFilter = QueueLogic.TryParseRole(role);
    var now = DateTimeOffset.UtcNow;

    var items = branch.Staff
        .Where(s => roleFilter is null || s.Role == roleFilter.Value)
        .Select(s => QueueLogic.BuildStaffQueueItem(s, branch, now))
        .ToList();

    return Results.Ok(items);
});

branches.MapGet("/{branchId:guid}/stations", async (Guid branchId, PgRepository repo, CancellationToken ct) =>
{
    var branch = await repo.GetBranchStateAsync(branchId, ct);
    if (branch is null)
    {
        return Results.NotFound(new ErrorResponse("branch_not_found"));
    }

    var now = DateTimeOffset.UtcNow;
    var items = branch.Stations
        .Select(s => QueueLogic.BuildStationOverview(s, branch, now))
        .ToList();

    return Results.Ok(items);
});

app.Run();

record ApiInfo(string Name, string Version);
record HealthStatus(string Status, DateTimeOffset UtcNow);
record BranchSummary(Guid Id, string Name);
record ErrorResponse(string Code);

record CheckInRequest(string Name, PriorityLevel? Priority, bool IsVip, bool IsLate, string? Note);
record UpdateStatusRequest(CustomerStatus Status, Guid? AssignedStaffId, StationType? Station);
record NoteRequest(string? Note);
record FlagRequest(bool? IsVip, bool? IsLate, PriorityLevel? Priority);
record HandoffRequest(Guid ToStaffId);
record AvailabilityRequest(bool IsAvailable);

record CustomerSummary(
    Guid Id,
    string Name,
    CustomerStatus Status,
    DateTimeOffset CheckInAt,
    double TimeSinceCheckInMinutes,
    double? TimeInStatusMinutes,
    PriorityLevel Priority,
    bool IsVip,
    bool IsLate,
    string? Note,
    Guid? AssignedStaffId,
    string? AssignedStaffName,
    StationType? Station);

record StaffSummary(Guid Id, string Name, StaffRole Role, bool IsAvailable, Guid? CurrentCustomerId);

record QueueCustomer(Guid Id, string Name, CustomerStatus Status, PriorityLevel Priority, bool IsVip, DateTimeOffset CheckInAt);

record StaffQueueItem(
    Guid StaffId,
    string StaffName,
    StaffRole Role,
    bool IsAvailable,
    QueueCustomer? CurrentCustomer,
    QueueCustomer? NextCustomer,
    int WaitingCount);

record StationOverview(
    Guid StationId,
    string StationName,
    StationType Type,
    int CustomerCount,
    bool IsBottleneck,
    IReadOnlyList<QueueCustomer> Customers,
    IReadOnlyList<StaffSummary> StaffOnStation);

record Branch(Guid Id, string Name);
record Station(Guid Id, string Name, StationType Type);

class BranchState
{
    public BranchState(Branch branch, List<Customer> customers, List<StaffMember> staff, List<Station> stations)
    {
        Branch = branch;
        Customers = customers;
        Staff = staff;
        Stations = stations;
    }

    public Branch Branch { get; }
    public List<Customer> Customers { get; }
    public List<StaffMember> Staff { get; }
    public List<Station> Stations { get; }
}

class StaffMember
{
    public StaffMember(Guid id, string name, StaffRole role, bool isAvailable, Guid? currentCustomerId)
    {
        Id = id;
        Name = name;
        Role = role;
        IsAvailable = isAvailable;
        CurrentCustomerId = currentCustomerId;
    }

    public Guid Id { get; }
    public string Name { get; }
    public StaffRole Role { get; }
    public bool IsAvailable { get; set; }
    public Guid? CurrentCustomerId { get; set; }
}

class Customer
{
    public required Guid Id { get; set; }
    public required string Name { get; set; }
    public required CustomerStatus Status { get; set; }
    public required DateTimeOffset CheckInAt { get; set; }
    public DateTimeOffset? StatusUpdatedAt { get; set; }
    public PriorityLevel Priority { get; set; }
    public bool IsVip { get; set; }
    public bool IsLate { get; set; }
    public string? Note { get; set; }
    public Guid? AssignedStaffId { get; set; }
    public StationType? Station { get; set; }
}

class AppSettings
{
    public AppSettings(string connectionString)
    {
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public static AppSettings FromEnvironment(IReadOnlyDictionary<string, string> fileValues)
    {
        var connectionString = GetValue(fileValues, "DB_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            return new AppSettings(connectionString);
        }

        var host = GetRequired(fileValues, "DB_HOST");
        var port = GetOptional(fileValues, "DB_PORT", "5432");
        var dbName = GetRequired(fileValues, "DB_NAME");
        var user = GetRequired(fileValues, "DB_USER");
        var password = GetRequired(fileValues, "DB_PASSWORD");
        var sslMode = GetOptional(fileValues, "DB_SSLMODE", "Prefer");

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = int.Parse(port),
            Database = dbName,
            Username = user,
            Password = password,
            SslMode = Enum.TryParse<SslMode>(sslMode, true, out var parsed) ? parsed : SslMode.Prefer
        };

        return new AppSettings(builder.ConnectionString);
    }

    private static string GetRequired(IReadOnlyDictionary<string, string> fileValues, string key)
    {
        var value = GetValue(fileValues, key);
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        throw new InvalidOperationException($"Missing required environment variable '{key}'.");
    }

    private static string GetOptional(IReadOnlyDictionary<string, string> fileValues, string key, string fallback)
    {
        var value = GetValue(fileValues, key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static string? GetValue(IReadOnlyDictionary<string, string> fileValues, string key)
    {
        return fileValues.TryGetValue(key, out var fromFile)
            ? fromFile
            : Environment.GetEnvironmentVariable(key);
    }
}

static class EnvLoader
{
    public static IReadOnlyDictionary<string, string> LoadFromFile(string path)
    {
        if (!File.Exists(path))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in File.ReadAllLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
            {
                continue;
            }

            var separatorIndex = line.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var key = line[..separatorIndex].Trim();
            var value = line[(separatorIndex + 1)..].Trim();
            if (value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"'))
            {
                value = value[1..^1];
            }

            values[key] = value;
        }

        return values;
    }
}

class PgRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public PgRepository(AppSettings settings)
    {
        _dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
    }

    public async Task EnsureCreatedAndSeedAsync(CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS branches (
    id uuid PRIMARY KEY,
    name text NOT NULL
);
CREATE TABLE IF NOT EXISTS stations (
    id uuid PRIMARY KEY,
    branch_id uuid NOT NULL REFERENCES branches(id) ON DELETE CASCADE,
    name text NOT NULL,
    type text NOT NULL
);
CREATE TABLE IF NOT EXISTS staff (
    id uuid PRIMARY KEY,
    branch_id uuid NOT NULL REFERENCES branches(id) ON DELETE CASCADE,
    name text NOT NULL,
    role text NOT NULL,
    is_available boolean NOT NULL,
    current_customer_id uuid NULL
);
CREATE TABLE IF NOT EXISTS customers (
    id uuid PRIMARY KEY,
    branch_id uuid NOT NULL REFERENCES branches(id) ON DELETE CASCADE,
    name text NOT NULL,
    status text NOT NULL,
    check_in_at timestamptz NOT NULL,
    status_updated_at timestamptz NULL,
    priority int NOT NULL,
    is_vip boolean NOT NULL,
    is_late boolean NOT NULL,
    note text NULL,
    assigned_staff_id uuid NULL,
    station text NULL
);
";
        await cmd.ExecuteNonQueryAsync(ct);

        await using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM branches";
        var count = (long)(await countCmd.ExecuteScalarAsync(ct) ?? 0L);
        if (count > 0)
        {
            return;
        }

        var branchId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var insertBranch = new NpgsqlCommand("INSERT INTO branches (id, name) VALUES (@id, @name)", conn, tx))
        {
            insertBranch.Parameters.AddWithValue("id", branchId);
            insertBranch.Parameters.AddWithValue("name", "Main Branch");
            await insertBranch.ExecuteNonQueryAsync(ct);
        }

        var stations = new[]
        {
            new Station(Guid.NewGuid(), "Reception", StationType.Reception),
            new Station(Guid.NewGuid(), "Consultation", StationType.Consultation),
            new Station(Guid.NewGuid(), "Preparation", StationType.Prep),
            new Station(Guid.NewGuid(), "Procedure", StationType.Procedure),
            new Station(Guid.NewGuid(), "Aftercare", StationType.Aftercare)
        };

        foreach (var station in stations)
        {
            await using var insertStation = new NpgsqlCommand(
                "INSERT INTO stations (id, branch_id, name, type) VALUES (@id, @branchId, @name, @type)", conn, tx);
            insertStation.Parameters.AddWithValue("id", station.Id);
            insertStation.Parameters.AddWithValue("branchId", branchId);
            insertStation.Parameters.AddWithValue("name", station.Name);
            insertStation.Parameters.AddWithValue("type", station.Type.ToString());
            await insertStation.ExecuteNonQueryAsync(ct);
        }

        var staffMembers = new[]
        {
            new StaffMember(Guid.NewGuid(), "Mira", StaffRole.SalesAssistant, true, null),
            new StaffMember(Guid.NewGuid(), "Kai", StaffRole.Sales, true, null),
            new StaffMember(Guid.NewGuid(), "Dr. Lin", StaffRole.Doctor, true, null),
            new StaffMember(Guid.NewGuid(), "Dr. Noah", StaffRole.Doctor, true, null),
            new StaffMember(Guid.NewGuid(), "Pim", StaffRole.Treatment, true, null),
            new StaffMember(Guid.NewGuid(), "Fern", StaffRole.Treatment, true, null)
        };

        foreach (var staff in staffMembers)
        {
            await using var insertStaff = new NpgsqlCommand(
                "INSERT INTO staff (id, branch_id, name, role, is_available, current_customer_id) VALUES (@id, @branchId, @name, @role, @available, @currentCustomerId)", conn, tx);
            insertStaff.Parameters.AddWithValue("id", staff.Id);
            insertStaff.Parameters.AddWithValue("branchId", branchId);
            insertStaff.Parameters.AddWithValue("name", staff.Name);
            insertStaff.Parameters.AddWithValue("role", staff.Role.ToString());
            insertStaff.Parameters.AddWithValue("available", staff.IsAvailable);
            insertStaff.Parameters.AddWithValue("currentCustomerId", (object?)staff.CurrentCustomerId ?? DBNull.Value);
            await insertStaff.ExecuteNonQueryAsync(ct);
        }

        var customers = new[]
        {
            new Customer
            {
                Id = Guid.NewGuid(),
                Name = "Arun",
                Status = CustomerStatus.WaitingConsult,
                CheckInAt = now.AddMinutes(-20),
                StatusUpdatedAt = now.AddMinutes(-20),
                Priority = PriorityLevel.Normal,
                IsVip = false,
                IsLate = false,
                Note = "Consult about treatment plan",
                Station = StationType.Consultation
            },
            new Customer
            {
                Id = Guid.NewGuid(),
                Name = "Nina",
                Status = CustomerStatus.InPrep,
                CheckInAt = now.AddMinutes(-35),
                StatusUpdatedAt = now.AddMinutes(-10),
                Priority = PriorityLevel.High,
                IsVip = true,
                IsLate = false,
                Note = "VIP - numbing cream",
                Station = StationType.Prep
            },
            new Customer
            {
                Id = Guid.NewGuid(),
                Name = "Somchai",
                Status = CustomerStatus.WaitingProcedure,
                CheckInAt = now.AddMinutes(-50),
                StatusUpdatedAt = now.AddMinutes(-5),
                Priority = PriorityLevel.High,
                IsVip = false,
                IsLate = true,
                Note = "Late arrival",
                Station = StationType.Procedure
            }
        };

        foreach (var customer in customers)
        {
            await using var insertCustomer = new NpgsqlCommand(
                @"INSERT INTO customers (id, branch_id, name, status, check_in_at, status_updated_at, priority, is_vip, is_late, note, assigned_staff_id, station)
                  VALUES (@id, @branchId, @name, @status, @checkIn, @statusUpdated, @priority, @vip, @late, @note, @assignedStaffId, @station)", conn, tx);
            insertCustomer.Parameters.AddWithValue("id", customer.Id);
            insertCustomer.Parameters.AddWithValue("branchId", branchId);
            insertCustomer.Parameters.AddWithValue("name", customer.Name);
            insertCustomer.Parameters.AddWithValue("status", customer.Status.ToString());
            insertCustomer.Parameters.AddWithValue("checkIn", customer.CheckInAt);
            insertCustomer.Parameters.AddWithValue("statusUpdated", (object?)customer.StatusUpdatedAt ?? DBNull.Value);
            insertCustomer.Parameters.AddWithValue("priority", (int)customer.Priority);
            insertCustomer.Parameters.AddWithValue("vip", customer.IsVip);
            insertCustomer.Parameters.AddWithValue("late", customer.IsLate);
            insertCustomer.Parameters.AddWithValue("note", (object?)customer.Note ?? DBNull.Value);
            insertCustomer.Parameters.AddWithValue("assignedStaffId", (object?)customer.AssignedStaffId ?? DBNull.Value);
            insertCustomer.Parameters.AddWithValue("station", (object?)customer.Station?.ToString() ?? DBNull.Value);
            await insertCustomer.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<BranchSummary>> GetBranchesAsync(CancellationToken ct)
    {
        var results = new List<BranchSummary>();
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name FROM branches ORDER BY name";

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new BranchSummary(reader.GetGuid(0), reader.GetString(1)));
        }

        return results;
    }

    public async Task<bool> BranchExistsAsync(Guid branchId, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM branches WHERE id = @id";
        cmd.Parameters.AddWithValue("id", branchId);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is not null;
    }

    public async Task<BranchState?> GetBranchStateAsync(Guid branchId, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);

        Branch? branch;
        await using (var branchCmd = conn.CreateCommand())
        {
            branchCmd.CommandText = "SELECT id, name FROM branches WHERE id = @id";
            branchCmd.Parameters.AddWithValue("id", branchId);
            await using var branchReader = await branchCmd.ExecuteReaderAsync(ct);
            if (!await branchReader.ReadAsync(ct))
            {
                return null;
            }

            branch = new Branch(branchReader.GetGuid(0), branchReader.GetString(1));
        }

        var staff = new List<StaffMember>();
        await using (var staffCmd = conn.CreateCommand())
        {
            staffCmd.CommandText = "SELECT id, name, role, is_available, current_customer_id FROM staff WHERE branch_id = @branchId";
            staffCmd.Parameters.AddWithValue("branchId", branchId);
            await using var staffReader = await staffCmd.ExecuteReaderAsync(ct);
            while (await staffReader.ReadAsync(ct))
            {
                var role = ParseEnum(staffReader.GetString(2), StaffRole.SalesAssistant);
                var currentCustomerId = staffReader.IsDBNull(4) ? (Guid?)null : staffReader.GetGuid(4);
                staff.Add(new StaffMember(
                    staffReader.GetGuid(0),
                    staffReader.GetString(1),
                    role,
                    staffReader.GetBoolean(3),
                    currentCustomerId));
            }
        }

        var stations = new List<Station>();
        await using (var stationCmd = conn.CreateCommand())
        {
            stationCmd.CommandText = "SELECT id, name, type FROM stations WHERE branch_id = @branchId";
            stationCmd.Parameters.AddWithValue("branchId", branchId);
            await using var stationReader = await stationCmd.ExecuteReaderAsync(ct);
            while (await stationReader.ReadAsync(ct))
            {
                var type = ParseEnum(stationReader.GetString(2), StationType.Reception);
                stations.Add(new Station(stationReader.GetGuid(0), stationReader.GetString(1), type));
            }
        }

        var customers = new List<Customer>();
        await using (var customerCmd = conn.CreateCommand())
        {
            customerCmd.CommandText = @"SELECT id, name, status, check_in_at, status_updated_at, priority, is_vip, is_late, note, assigned_staff_id, station
                                        FROM customers WHERE branch_id = @branchId";
            customerCmd.Parameters.AddWithValue("branchId", branchId);
            await using var customerReader = await customerCmd.ExecuteReaderAsync(ct);
            while (await customerReader.ReadAsync(ct))
            {
                var status = ParseEnum(customerReader.GetString(2), CustomerStatus.CheckedIn);
                var station = customerReader.IsDBNull(10) ? (StationType?)null : ParseEnum(customerReader.GetString(10), StationType.Reception);
                var priorityValue = customerReader.GetInt32(5);
                var priority = Enum.IsDefined(typeof(PriorityLevel), priorityValue)
                    ? (PriorityLevel)priorityValue
                    : PriorityLevel.Normal;

                customers.Add(new Customer
                {
                    Id = customerReader.GetGuid(0),
                    Name = customerReader.GetString(1),
                    Status = status,
                    CheckInAt = customerReader.GetFieldValue<DateTimeOffset>(3),
                    StatusUpdatedAt = customerReader.IsDBNull(4) ? null : customerReader.GetFieldValue<DateTimeOffset>(4),
                    Priority = priority,
                    IsVip = customerReader.GetBoolean(6),
                    IsLate = customerReader.GetBoolean(7),
                    Note = customerReader.IsDBNull(8) ? null : customerReader.GetString(8),
                    AssignedStaffId = customerReader.IsDBNull(9) ? (Guid?)null : customerReader.GetGuid(9),
                    Station = station
                });
            }
        }

        return new BranchState(branch, customers, staff, stations);
    }

    public async Task<Customer?> CheckInCustomerAsync(Guid branchId, CheckInRequest request, CancellationToken ct)
    {
        if (!await BranchExistsAsync(branchId, ct))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            Status = CustomerStatus.WaitingConsult,
            CheckInAt = now,
            StatusUpdatedAt = now,
            Priority = request.Priority ?? PriorityLevel.Normal,
            IsVip = request.IsVip,
            IsLate = request.IsLate,
            Note = request.Note?.Trim(),
            Station = StationType.Consultation
        };

        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO customers (id, branch_id, name, status, check_in_at, status_updated_at, priority, is_vip, is_late, note, assigned_staff_id, station)
                            VALUES (@id, @branchId, @name, @status, @checkIn, @statusUpdated, @priority, @vip, @late, @note, @assignedStaffId, @station)";
        cmd.Parameters.AddWithValue("id", customer.Id);
        cmd.Parameters.AddWithValue("branchId", branchId);
        cmd.Parameters.AddWithValue("name", customer.Name);
        cmd.Parameters.AddWithValue("status", customer.Status.ToString());
        cmd.Parameters.AddWithValue("checkIn", customer.CheckInAt);
        cmd.Parameters.AddWithValue("statusUpdated", (object?)customer.StatusUpdatedAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("priority", (int)customer.Priority);
        cmd.Parameters.AddWithValue("vip", customer.IsVip);
        cmd.Parameters.AddWithValue("late", customer.IsLate);
        cmd.Parameters.AddWithValue("note", (object?)customer.Note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("assignedStaffId", (object?)customer.AssignedStaffId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("station", (object?)customer.Station?.ToString() ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);

        return customer;
    }

    public async Task<Customer?> UpdateCustomerStatusAsync(Guid branchId, Guid customerId, UpdateStatusRequest request, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var customer = await GetCustomerAsync(conn, tx, branchId, customerId, ct);
        if (customer is null)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        var previousStaffId = customer.AssignedStaffId;
        var status = request.Status;
        var station = request.Station ?? QueueLogic.GetStationForStatus(status);
        var assignedStaffId = request.AssignedStaffId ?? customer.AssignedStaffId;

        await using (var updateCmd = new NpgsqlCommand(
            "UPDATE customers SET status = @status, status_updated_at = @updated, station = @station, assigned_staff_id = @assigned WHERE id = @id AND branch_id = @branchId",
            conn,
            tx))
        {
            updateCmd.Parameters.AddWithValue("status", status.ToString());
            updateCmd.Parameters.AddWithValue("updated", DateTimeOffset.UtcNow);
            updateCmd.Parameters.AddWithValue("station", (object?)station?.ToString() ?? DBNull.Value);
            updateCmd.Parameters.AddWithValue("assigned", (object?)assignedStaffId ?? DBNull.Value);
            updateCmd.Parameters.AddWithValue("id", customerId);
            updateCmd.Parameters.AddWithValue("branchId", branchId);
            await updateCmd.ExecuteNonQueryAsync(ct);
        }

        if (previousStaffId.HasValue)
        {
            await ClearStaffCurrentAsync(conn, tx, previousStaffId.Value, customerId, ct);
        }

        if (assignedStaffId.HasValue && QueueLogic.IsInProgress(status))
        {
            await SetStaffCurrentAsync(conn, tx, assignedStaffId.Value, customerId, ct);
        }

        await tx.CommitAsync(ct);

        customer.Status = status;
        customer.StatusUpdatedAt = DateTimeOffset.UtcNow;
        customer.Station = station;
        customer.AssignedStaffId = assignedStaffId;
        return customer;
    }

    public async Task<Customer?> UpdateCustomerNoteAsync(Guid branchId, Guid customerId, NoteRequest request, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var customer = await GetCustomerAsync(conn, tx, branchId, customerId, ct);
        if (customer is null)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        await using (var updateCmd = new NpgsqlCommand(
            "UPDATE customers SET note = @note WHERE id = @id AND branch_id = @branchId",
            conn,
            tx))
        {
            updateCmd.Parameters.AddWithValue("note", (object?)request.Note?.Trim() ?? DBNull.Value);
            updateCmd.Parameters.AddWithValue("id", customerId);
            updateCmd.Parameters.AddWithValue("branchId", branchId);
            await updateCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        customer.Note = request.Note?.Trim();
        return customer;
    }

    public async Task<Customer?> UpdateCustomerFlagAsync(Guid branchId, Guid customerId, FlagRequest request, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var customer = await GetCustomerAsync(conn, tx, branchId, customerId, ct);
        if (customer is null)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        var isVip = request.IsVip ?? customer.IsVip;
        var isLate = request.IsLate ?? customer.IsLate;
        var priority = request.Priority ?? customer.Priority;

        await using (var updateCmd = new NpgsqlCommand(
            "UPDATE customers SET is_vip = @vip, is_late = @late, priority = @priority WHERE id = @id AND branch_id = @branchId",
            conn,
            tx))
        {
            updateCmd.Parameters.AddWithValue("vip", isVip);
            updateCmd.Parameters.AddWithValue("late", isLate);
            updateCmd.Parameters.AddWithValue("priority", (int)priority);
            updateCmd.Parameters.AddWithValue("id", customerId);
            updateCmd.Parameters.AddWithValue("branchId", branchId);
            await updateCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        customer.IsVip = isVip;
        customer.IsLate = isLate;
        customer.Priority = priority;
        return customer;
    }

    public async Task<Customer?> MarkNoShowAsync(Guid branchId, Guid customerId, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var customer = await GetCustomerAsync(conn, tx, branchId, customerId, ct);
        if (customer is null)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        await using (var updateCmd = new NpgsqlCommand(
            "UPDATE customers SET status = @status, status_updated_at = @updated, station = NULL WHERE id = @id AND branch_id = @branchId",
            conn,
            tx))
        {
            updateCmd.Parameters.AddWithValue("status", CustomerStatus.NoShow.ToString());
            updateCmd.Parameters.AddWithValue("updated", DateTimeOffset.UtcNow);
            updateCmd.Parameters.AddWithValue("id", customerId);
            updateCmd.Parameters.AddWithValue("branchId", branchId);
            await updateCmd.ExecuteNonQueryAsync(ct);
        }

        if (customer.AssignedStaffId.HasValue)
        {
            await ClearStaffCurrentAsync(conn, tx, customer.AssignedStaffId.Value, customerId, ct);
        }

        await tx.CommitAsync(ct);

        customer.Status = CustomerStatus.NoShow;
        customer.StatusUpdatedAt = DateTimeOffset.UtcNow;
        customer.Station = null;
        return customer;
    }

    public async Task<Customer?> HandoffCustomerAsync(Guid branchId, Guid customerId, HandoffRequest request, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var customer = await GetCustomerAsync(conn, tx, branchId, customerId, ct);
        if (customer is null)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        await using (var updateCmd = new NpgsqlCommand(
            "UPDATE customers SET assigned_staff_id = @assigned WHERE id = @id AND branch_id = @branchId",
            conn,
            tx))
        {
            updateCmd.Parameters.AddWithValue("assigned", request.ToStaffId);
            updateCmd.Parameters.AddWithValue("id", customerId);
            updateCmd.Parameters.AddWithValue("branchId", branchId);
            await updateCmd.ExecuteNonQueryAsync(ct);
        }

        if (customer.AssignedStaffId.HasValue)
        {
            await ClearStaffCurrentAsync(conn, tx, customer.AssignedStaffId.Value, customerId, ct);
        }

        if (QueueLogic.IsInProgress(customer.Status))
        {
            await SetStaffCurrentAsync(conn, tx, request.ToStaffId, customerId, ct);
        }

        await tx.CommitAsync(ct);

        customer.AssignedStaffId = request.ToStaffId;
        return customer;
    }

    public async Task<StaffSummary?> UpdateStaffAvailabilityAsync(Guid branchId, Guid staffId, AvailabilityRequest request, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var staff = await GetStaffAsync(conn, tx, branchId, staffId, ct);
        if (staff is null)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        await using (var updateCmd = new NpgsqlCommand(
            "UPDATE staff SET is_available = @available WHERE id = @id AND branch_id = @branchId",
            conn,
            tx))
        {
            updateCmd.Parameters.AddWithValue("available", request.IsAvailable);
            updateCmd.Parameters.AddWithValue("id", staffId);
            updateCmd.Parameters.AddWithValue("branchId", branchId);
            await updateCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        staff.IsAvailable = request.IsAvailable;
        return QueueLogic.ToStaffSummary(staff);
    }

    private static async Task<Customer?> GetCustomerAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid branchId, Guid customerId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, name, status, check_in_at, status_updated_at, priority, is_vip, is_late, note, assigned_staff_id, station
              FROM customers WHERE id = @id AND branch_id = @branchId", conn, tx);
        cmd.Parameters.AddWithValue("id", customerId);
        cmd.Parameters.AddWithValue("branchId", branchId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var status = ParseEnum(reader.GetString(2), CustomerStatus.CheckedIn);
        var station = reader.IsDBNull(10) ? (StationType?)null : ParseEnum(reader.GetString(10), StationType.Reception);
        var priorityValue = reader.GetInt32(5);
        var priority = Enum.IsDefined(typeof(PriorityLevel), priorityValue)
            ? (PriorityLevel)priorityValue
            : PriorityLevel.Normal;

        return new Customer
        {
            Id = reader.GetGuid(0),
            Name = reader.GetString(1),
            Status = status,
            CheckInAt = reader.GetFieldValue<DateTimeOffset>(3),
            StatusUpdatedAt = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
            Priority = priority,
            IsVip = reader.GetBoolean(6),
            IsLate = reader.GetBoolean(7),
            Note = reader.IsDBNull(8) ? null : reader.GetString(8),
            AssignedStaffId = reader.IsDBNull(9) ? (Guid?)null : reader.GetGuid(9),
            Station = station
        };
    }

    private static async Task<StaffMember?> GetStaffAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid branchId, Guid staffId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT id, name, role, is_available, current_customer_id FROM staff WHERE id = @id AND branch_id = @branchId",
            conn,
            tx);
        cmd.Parameters.AddWithValue("id", staffId);
        cmd.Parameters.AddWithValue("branchId", branchId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var role = ParseEnum(reader.GetString(2), StaffRole.SalesAssistant);
        var currentCustomerId = reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4);

        return new StaffMember(
            reader.GetGuid(0),
            reader.GetString(1),
            role,
            reader.GetBoolean(3),
            currentCustomerId);
    }

    private static async Task ClearStaffCurrentAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid staffId, Guid customerId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "UPDATE staff SET current_customer_id = NULL WHERE id = @staffId AND current_customer_id = @customerId",
            conn,
            tx);
        cmd.Parameters.AddWithValue("staffId", staffId);
        cmd.Parameters.AddWithValue("customerId", customerId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task SetStaffCurrentAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid staffId, Guid customerId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "UPDATE staff SET current_customer_id = @customerId WHERE id = @staffId",
            conn,
            tx);
        cmd.Parameters.AddWithValue("staffId", staffId);
        cmd.Parameters.AddWithValue("customerId", customerId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static TEnum ParseEnum<TEnum>(string value, TEnum fallback) where TEnum : struct, Enum
        => Enum.TryParse<TEnum>(value, true, out var parsed) ? parsed : fallback;
}

static class QueueLogic
{
    private const int BottleneckMinutes = 20;
    private const int BottleneckCount = 3;

    public static CustomerSummary ToCustomerSummary(Customer customer, IReadOnlyList<StaffMember> staff, DateTimeOffset now)
    {
        var staffName = staff.FirstOrDefault(s => s.Id == customer.AssignedStaffId)?.Name;
        var timeInStatus = customer.StatusUpdatedAt.HasValue
            ? (now - customer.StatusUpdatedAt.Value).TotalMinutes
            : (double?)null;

        return new CustomerSummary(
            customer.Id,
            customer.Name,
            customer.Status,
            customer.CheckInAt,
            (now - customer.CheckInAt).TotalMinutes,
            timeInStatus,
            customer.Priority,
            customer.IsVip,
            customer.IsLate,
            customer.Note,
            customer.AssignedStaffId,
            staffName,
            customer.Station);
    }

    public static StaffSummary ToStaffSummary(StaffMember staff)
        => new(staff.Id, staff.Name, staff.Role, staff.IsAvailable, staff.CurrentCustomerId);

    public static StaffQueueItem BuildStaffQueueItem(StaffMember staff, BranchState branch, DateTimeOffset now)
    {
        var currentCustomer = branch.Customers
            .FirstOrDefault(c => c.AssignedStaffId == staff.Id && IsInProgress(c.Status));

        var waitingCustomers = branch.Customers
            .Where(c => IsWaitingForRole(c.Status, staff.Role))
            .Where(c => c.AssignedStaffId is null || c.AssignedStaffId == staff.Id)
            .OrderByDescending(c => c.IsVip)
            .ThenByDescending(c => c.Priority)
            .ThenBy(c => c.CheckInAt)
            .ToList();

        var nextCustomer = waitingCustomers.FirstOrDefault();

        return new StaffQueueItem(
            staff.Id,
            staff.Name,
            staff.Role,
            staff.IsAvailable,
            currentCustomer is null ? null : ToQueueCustomer(currentCustomer),
            nextCustomer is null ? null : ToQueueCustomer(nextCustomer),
            waitingCustomers.Count);
    }

    public static StationOverview BuildStationOverview(Station station, BranchState branch, DateTimeOffset now)
    {
        var stationCustomers = branch.Customers
            .Where(c => (c.Station ?? GetStationForStatus(c.Status)) == station.Type)
            .Select(ToQueueCustomer)
            .ToList();

        var staffOnStation = branch.Staff
            .Where(s => s.CurrentCustomerId.HasValue)
            .Where(s => branch.Customers.Any(c => c.Id == s.CurrentCustomerId && (c.Station ?? GetStationForStatus(c.Status)) == station.Type))
            .Select(ToStaffSummary)
            .ToList();

        var waitingTooLong = branch.Customers
            .Where(c => (c.Station ?? GetStationForStatus(c.Status)) == station.Type)
            .Where(c => IsWaitingStatus(c.Status))
            .Any(c => (now - (c.StatusUpdatedAt ?? c.CheckInAt)).TotalMinutes >= BottleneckMinutes);

        var isBottleneck = waitingTooLong || stationCustomers.Count >= BottleneckCount;

        return new StationOverview(
            station.Id,
            station.Name,
            station.Type,
            stationCustomers.Count,
            isBottleneck,
            stationCustomers,
            staffOnStation);
    }

    public static QueueCustomer ToQueueCustomer(Customer customer)
        => new(customer.Id, customer.Name, customer.Status, customer.Priority, customer.IsVip, customer.CheckInAt);

    public static StationType? GetStationForStatus(CustomerStatus status)
    {
        return status switch
        {
            CustomerStatus.CheckedIn => StationType.Reception,
            CustomerStatus.WaitingConsult or CustomerStatus.InConsult => StationType.Consultation,
            CustomerStatus.WaitingPrep or CustomerStatus.InPrep => StationType.Prep,
            CustomerStatus.WaitingProcedure or CustomerStatus.InProcedure => StationType.Procedure,
            CustomerStatus.WaitingAftercare or CustomerStatus.InAftercare => StationType.Aftercare,
            _ => null
        };
    }

    public static bool IsWaitingStatus(CustomerStatus status)
        => status is CustomerStatus.CheckedIn
            or CustomerStatus.WaitingConsult
            or CustomerStatus.WaitingPrep
            or CustomerStatus.WaitingProcedure
            or CustomerStatus.WaitingAftercare;

    public static bool IsWaitingForRole(CustomerStatus status, StaffRole role)
    {
        return role switch
        {
            StaffRole.SalesAssistant => status is CustomerStatus.CheckedIn,
            StaffRole.Sales => status is CustomerStatus.WaitingConsult,
            StaffRole.Treatment => status is CustomerStatus.WaitingPrep or CustomerStatus.WaitingAftercare,
            StaffRole.Doctor => status is CustomerStatus.WaitingProcedure,
            _ => false
        };
    }

    public static bool IsInProgress(CustomerStatus status)
        => status is CustomerStatus.InConsult
            or CustomerStatus.InPrep
            or CustomerStatus.InProcedure
            or CustomerStatus.InAftercare;

    public static CustomerStatus? TryParseStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        return Enum.TryParse<CustomerStatus>(status, true, out var parsed)
            ? parsed
            : null;
    }

    public static StaffRole? TryParseRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return null;
        }

        return Enum.TryParse<StaffRole>(role, true, out var parsed)
            ? parsed
            : null;
    }
}

static class Smoke
{
    public static async Task RunAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<PgRepository>();
        await repo.EnsureCreatedAndSeedAsync(CancellationToken.None);

        var branches = await repo.GetBranchesAsync(CancellationToken.None);
        Console.WriteLine(branches.Count > 0
            ? "Smoke test passed: branches available."
            : "Smoke test failed: no branches found.");
    }
}

enum CustomerStatus
{
    CheckedIn,
    WaitingConsult,
    InConsult,
    WaitingPrep,
    InPrep,
    WaitingProcedure,
    InProcedure,
    WaitingAftercare,
    InAftercare,
    Completed,
    NoShow,
    Left,
    OnHold
}

enum PriorityLevel
{
    Low = 0,
    Normal = 1,
    High = 2,
    Critical = 3
}

enum StaffRole
{
    SalesAssistant,
    Sales,
    Doctor,
    Treatment
}

enum StationType
{
    Reception,
    Consultation,
    Prep,
    Procedure,
    Aftercare
}
