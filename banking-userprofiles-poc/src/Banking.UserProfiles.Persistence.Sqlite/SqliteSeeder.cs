using Microsoft.Data.Sqlite;

namespace Banking.UserProfiles.Persistence.Sqlite;

/// <summary>Deterministic sample data: banking roles/permissions plus N users (~90% customers, ~10% staff).</summary>
public static class SqliteSeeder
{
    public static readonly string[] Permissions =
    [
        "ACCOUNT_READ","ACCOUNT_OPEN","ACCOUNT_CLOSE","ACCOUNT_FREEZE","ACCOUNT_TRANSFER",
        "PAYMENT_INITIATE","PAYMENT_APPROVE","PAYMENT_RELEASE","LOAN_READ","LOAN_ORIGINATE","LOAN_APPROVE",
        "CARD_READ","CARD_BLOCK","CARD_ISSUE","CUSTOMER_READ","CUSTOMER_UPDATE","KYC_REVIEW","KYC_APPROVE",
        "AML_ALERT_READ","AML_CASE_MANAGE","SAR_FILE","REPORT_VIEW","REPORT_EXPORT","AUDIT_LOG_READ",
        "USER_READ","USER_MANAGE","ROLE_MANAGE","LIMIT_OVERRIDE","FX_TRADE","FX_APPROVE",
        "LEDGER_READ","LEDGER_ADJUST","SWIFT_SEND","SWIFT_APPROVE","RISK_MODEL_READ","RISK_MODEL_EDIT",
        "COMPLAINT_HANDLE","STATEMENT_GENERATE","NOTIFICATION_SEND","SYSTEM_CONFIG"
    ];

    public static readonly Dictionary<string, string[]> RolePermissions = new()
    {
        ["CUSTOMER"] = ["ACCOUNT_READ","ACCOUNT_TRANSFER","CARD_READ","CARD_BLOCK","STATEMENT_GENERATE"],
        ["TELLER"] = ["ACCOUNT_READ","ACCOUNT_OPEN","CUSTOMER_READ","PAYMENT_INITIATE","CARD_READ","STATEMENT_GENERATE"],
        ["SENIOR_TELLER"] = ["ACCOUNT_READ","ACCOUNT_OPEN","ACCOUNT_CLOSE","CUSTOMER_READ","CUSTOMER_UPDATE","PAYMENT_INITIATE","PAYMENT_APPROVE","CARD_READ","STATEMENT_GENERATE"],
        ["BRANCH_MANAGER"] = ["ACCOUNT_READ","ACCOUNT_CLOSE","ACCOUNT_FREEZE","CUSTOMER_READ","CUSTOMER_UPDATE","PAYMENT_APPROVE","LIMIT_OVERRIDE","REPORT_VIEW","USER_READ"],
        ["LOAN_OFFICER"] = ["CUSTOMER_READ","LOAN_READ","LOAN_ORIGINATE","KYC_REVIEW"],
        ["CREDIT_ANALYST"] = ["CUSTOMER_READ","LOAN_READ","LOAN_APPROVE","RISK_MODEL_READ"],
        ["COMPLIANCE_OFFICER"] = ["CUSTOMER_READ","KYC_REVIEW","KYC_APPROVE","AML_ALERT_READ","SAR_FILE","REPORT_VIEW","AUDIT_LOG_READ"],
        ["AML_INVESTIGATOR"] = ["CUSTOMER_READ","AML_ALERT_READ","AML_CASE_MANAGE","SAR_FILE","ACCOUNT_FREEZE"],
        ["AUDITOR"] = ["ACCOUNT_READ","LEDGER_READ","REPORT_VIEW","REPORT_EXPORT","AUDIT_LOG_READ","USER_READ"],
        ["RISK_MANAGER"] = ["RISK_MODEL_READ","RISK_MODEL_EDIT","REPORT_VIEW","REPORT_EXPORT","LIMIT_OVERRIDE"],
        ["CARD_OPERATIONS"] = ["CARD_READ","CARD_BLOCK","CARD_ISSUE","CUSTOMER_READ","NOTIFICATION_SEND"],
        ["CUSTOMER_SUPPORT"] = ["CUSTOMER_READ","ACCOUNT_READ","CARD_READ","COMPLAINT_HANDLE","NOTIFICATION_SEND"],
        ["TREASURY_DEALER"] = ["FX_TRADE","FX_APPROVE","LEDGER_READ","SWIFT_SEND","SWIFT_APPROVE","PAYMENT_RELEASE"],
        ["SYSTEM_ADMIN"] = ["USER_READ","USER_MANAGE","ROLE_MANAGE","SYSTEM_CONFIG","AUDIT_LOG_READ"]
    };

    private static readonly string[] First = ["James","Mary","Amir","Sofia","Wei","Fatima","Liam","Noor","Chen","Aisha","Carlos","Elena","Raj","Priya","Omar","Hana","Lucas","Zara","Ivan","Mei"];
    private static readonly string[] Last = ["Smith","Garcia","Khan","Ng","Patel","Silva","Okafor","Rossi","Kim","Haddad","Muller","Dubois","Singh","Tanaka","Ali","Costa","Novak","Reyes","Bakr","Lopez"];
    private static readonly string[] DirectGrantPool = ["REPORT_VIEW","LIMIT_OVERRIDE","REPORT_EXPORT","NOTIFICATION_SEND"];

    /// <returns>true if data was inserted, false if the database already had users.</returns>
    public static async Task<bool> SeedAsync(string connectionString, int userCount = 100_000, int randomSeed = 42,
        Action<string>? log = null, CancellationToken ct = default)
    {
        var db = new SqliteDb(connectionString);
        await SqliteSchema.EnsureCreatedAsync(db, ct);
        await using var c = await db.OpenAsync(ct);

        var existing = Convert.ToInt64(await SqliteDb.ScalarAsync(c, "SELECT COUNT(*) FROM users", ct));
        if (existing > 0) { log?.Invoke($"Database already contains {existing:N0} users; skipping."); return false; }

        await SqliteDb.ExecAsync(c, "BEGIN IMMEDIATE", ct);
        try
        {
            var permId = new Dictionary<string, long>();
            for (var i = 0; i < Permissions.Length; i++)
            {
                permId[Permissions[i]] = i + 1;
                await SqliteDb.ExecAsync(c, "INSERT INTO permissions(id,name) VALUES(@i,@n)", ct, ("@i", i + 1), ("@n", Permissions[i]));
            }
            var roleId = new Dictionary<string, long>();
            var rid = 1L;
            foreach (var (role, perms) in RolePermissions)
            {
                roleId[role] = rid;
                await SqliteDb.ExecAsync(c, "INSERT INTO roles(id,name) VALUES(@i,@n)", ct, ("@i", rid), ("@n", role));
                foreach (var p in perms)
                    await SqliteDb.ExecAsync(c, "INSERT INTO role_permissions(role_id,permission_id) VALUES(@r,@p)", ct, ("@r", rid), ("@p", permId[p]));
                rid++;
            }

            var staffRoles = RolePermissions.Keys.Where(r => r != "CUSTOMER").ToArray();
            var rng = new Random(randomSeed);
            var now = SqliteDb.Now();

            await using var insUser = SqliteDb.Cmd(c, "INSERT INTO users(id,username,email,full_name,status,version,updated_utc) VALUES(@id,@u,@e,@f,@s,1,@t)");
            var pId = insUser.Parameters.Add("@id", SqliteType.Integer);
            var pU = insUser.Parameters.Add("@u", SqliteType.Text);
            var pE = insUser.Parameters.Add("@e", SqliteType.Text);
            var pF = insUser.Parameters.Add("@f", SqliteType.Text);
            var pS = insUser.Parameters.Add("@s", SqliteType.Text);
            insUser.Parameters.AddWithValue("@t", now);

            await using var insRole = SqliteDb.Cmd(c, "INSERT INTO user_roles(user_id,role_id) VALUES(@u,@r)");
            var rU = insRole.Parameters.Add("@u", SqliteType.Integer);
            var rR = insRole.Parameters.Add("@r", SqliteType.Integer);
            await using var insPerm = SqliteDb.Cmd(c, "INSERT INTO user_permissions(user_id,permission_id) VALUES(@u,@p)");
            var pu = insPerm.Parameters.Add("@u", SqliteType.Integer);
            var pp = insPerm.Parameters.Add("@p", SqliteType.Integer);

            for (var id = 1; id <= userCount; id++)
            {
                var first = First[rng.Next(First.Length)];
                var last = Last[rng.Next(Last.Length)];
                var username = $"{first}.{last}.{id}".ToLowerInvariant();
                var roll = rng.Next(100);
                pId.Value = id; pU.Value = username; pE.Value = $"{username}@examplebank.test";
                pF.Value = $"{first} {last}";
                pS.Value = roll < 95 ? "ACTIVE" : roll < 99 ? "SUSPENDED" : "LOCKED";
                await insUser.ExecuteNonQueryAsync(ct);

                var isStaff = rng.Next(100) < 10;
                var roles = isStaff
                    ? Enumerable.Range(0, rng.Next(1, 4)).Select(_ => staffRoles[rng.Next(staffRoles.Length)]).Distinct().ToArray()
                    : ["CUSTOMER"];
                foreach (var r in roles) { rU.Value = id; rR.Value = roleId[r]; await insRole.ExecuteNonQueryAsync(ct); }

                if (isStaff && rng.Next(100) < 30)
                    foreach (var g in DirectGrantPool.OrderBy(_ => rng.Next()).Take(rng.Next(1, 3)))
                    { pu.Value = id; pp.Value = permId[g]; await insPerm.ExecuteNonQueryAsync(ct); }

                if (id % 20_000 == 0) log?.Invoke($"  seeded {id:N0}/{userCount:N0} users");
            }
            await SqliteDb.ExecAsync(c, "COMMIT", ct);
            log?.Invoke($"Seeded {userCount:N0} users, {RolePermissions.Count} roles, {Permissions.Length} permissions.");
            return true;
        }
        catch { await SqliteDb.ExecAsync(c, "ROLLBACK", CancellationToken.None); throw; }
    }
}
