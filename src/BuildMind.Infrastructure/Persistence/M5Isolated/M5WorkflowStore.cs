using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.M5Isolated;

// Explicit disposable schema only; outside canonical configuration discovery.
internal static class M5D06D07Schema
{
    internal static readonly string[] Statements = [
        """
        CREATE TABLE m5_isolated_workflow (
          feature_key VARCHAR(12) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          item_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          project_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          actor_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          auth_version BIGINT NOT NULL, state_version BIGINT NOT NULL,
          create_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          transition_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL,
          payload LONGTEXT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
          auxiliary LONGTEXT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL,
          PRIMARY KEY(feature_key,item_key), KEY ix_m5_workflow_project(feature_key,project_key),
          CHECK(auth_version>0), CHECK(state_version IN (1,2)),
          CHECK(OCTET_LENGTH(payload)<=2097152), CHECK(feature_key<>'architect' OR OCTET_LENGTH(payload)<=16384), CHECK(auxiliary IS NULL OR OCTET_LENGTH(auxiliary)<=2097152)
        ) ENGINE=InnoDB;
        """,
        """
        CREATE TABLE m5_isolated_authority_fixture (
          feature_key VARCHAR(12) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          item_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          project_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          actor_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          auth_version BIGINT NOT NULL,
          proposal_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          source_key CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          expiry_ticks BIGINT NOT NULL,
          PRIMARY KEY(feature_key,item_key), CHECK(auth_version>0)
        ) ENGINE=InnoDB;
        """
    ];
}
internal sealed class M5WorkflowRow
{
    public string ItemKey {get;set;} = "";
    public string ProjectKey {get;set;} = "";
    public string ActorKey {get;set;} = "";
    public long AuthVersion {get;set;}
    public long StateVersion {get;set;}
    public string CreateHash {get;set;} = "";
    public string? TransitionHash {get;set;}
    public string Payload {get;set;} = "";
    public string? Auxiliary {get;set;}
}
internal sealed class M5FixtureGrant
{
    public string SourceKey {get;set;} = "";
    public long ExpiryTicks {get;set;}
}
// A scoped trusted identity/authorization snapshot is required; project lock acquired before feature access.
// Synthetic authority is disabled unless explicitly enabled by an isolated test composition.
internal sealed class M5WorkflowStore(BuildMindDbContext context, TransactionRunner transactions,
    ICurrentUser user, ProjectAuthorizationSnapshot scope, bool enableSyntheticAuthority = false, bool requireSessionVersion = false)
{
    internal BuildMindDbContext Context => context;
    internal ProjectAuthorizationSnapshot Scope => scope;
    internal bool SyntheticAuthorityEnabled => enableSyntheticAuthority;
    internal static string Key(Guid id) => id.ToString("N");
    internal async Task<T> RunAsync<T>(Guid project, T denied, Func<CancellationToken,Task<T>> action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!user.IsAuthenticated || user.UserId != scope.ActorId || user.GetRequiredUserId()!=scope.ActorId || project!=scope.ProjectId)
            return denied;
        if (context.ChangeTracker.HasChanges() || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Candidate requires a clean, independent context.");
        return await transactions.ExecuteAsync(async ct =>
        {
            if (!await new ProjectMutationAuthorization(context).LockAndCheckAsync(project,scope.ActorId,scope.Version.Value,ct)) return denied;
            // Explicit isolated HTTP mode: revalidate the authenticated session under the project lock.
            // Existing repository-only fixtures remain test-only and do not claim session authority.
            if(requireSessionVersion)
            {
                if(user.SessionVersion is not >0)return denied;
                var account=(await context.Database.SqlQuery<SessionRow>($"""
                    SELECT is_active AS IsActive, token_version AS TokenVersion FROM users WHERE id={scope.ActorId} FOR UPDATE
                    """).ToListAsync(ct)).SingleOrDefault();
                if(account is null||!account.IsActive||account.TokenVersion!=user.SessionVersion.Value)return denied;
            }
            return await action(ct);
        },token);
    }
    private sealed class SessionRow { public bool IsActive {get;set;} public long TokenVersion {get;set;} }
    internal async Task<M5WorkflowRow?> ReadAsync(string feature, Guid item, CancellationToken ct)
    {
        var rows=await context.Database.SqlQuery<M5WorkflowRow>($"""
            SELECT item_key AS ItemKey, project_key AS ProjectKey, actor_key AS ActorKey,
              auth_version AS AuthVersion,state_version AS StateVersion,create_hash AS CreateHash,
              transition_hash AS TransitionHash,payload AS Payload,auxiliary AS Auxiliary
            FROM m5_isolated_workflow WHERE feature_key={feature} AND item_key={Key(item)}
              AND project_key={Key(scope.ProjectId)} AND actor_key={Key(scope.ActorId)}
            """).ToListAsync(ct);
        return rows.SingleOrDefault();
    }
    internal async Task<List<M5WorkflowRow>> ListAsync(string feature, CancellationToken ct) =>
        await context.Database.SqlQuery<M5WorkflowRow>($"""
            SELECT item_key AS ItemKey, project_key AS ProjectKey, actor_key AS ActorKey,
              auth_version AS AuthVersion,state_version AS StateVersion,create_hash AS CreateHash,
              transition_hash AS TransitionHash,payload AS Payload,auxiliary AS Auxiliary
            FROM m5_isolated_workflow WHERE feature_key={feature} AND project_key={Key(scope.ProjectId)}
              AND actor_key={Key(scope.ActorId)} ORDER BY item_key LIMIT 101
            """).ToListAsync(ct);
    internal async Task<M5FixtureGrant?> GrantAsync(string feature,Guid item,string hash,CancellationToken ct)
    {
        if (!enableSyntheticAuthority) return null;
        var rows=await context.Database.SqlQuery<M5FixtureGrant>($"""
            SELECT source_key AS SourceKey, expiry_ticks AS ExpiryTicks FROM m5_isolated_authority_fixture
            WHERE feature_key={feature} AND item_key={Key(item)} AND project_key={Key(scope.ProjectId)}
              AND actor_key={Key(scope.ActorId)} AND auth_version={scope.Version.Value} AND proposal_hash={hash} FOR UPDATE
            """).ToListAsync(ct);
        return rows.SingleOrDefault();
    }
    internal async Task<bool> CurrentRequirementAsync(string key,CancellationToken ct) =>
        Guid.TryParseExact(key,"N",out var id) && await context.Set<RequirementHeadRecord>().AsNoTracking()
            .AnyAsync(h=>h.ProjectId==scope.ProjectId && h.CurrentRevisionId==id,ct);
    internal Task<int> InsertAsync(string feature,Guid item,string payload,string hash,string? aux,long authVersion,CancellationToken ct) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO m5_isolated_workflow (feature_key,item_key,project_key,actor_key,auth_version,state_version,create_hash,payload,auxiliary)
            VALUES ({feature},{Key(item)},{Key(scope.ProjectId)},{Key(scope.ActorId)},{authVersion},1,{hash},{payload},{aux})
            """,ct);
    internal Task<int> UpdateAsync(string feature,Guid item,string payload,string hash,long authVersion,CancellationToken ct) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE m5_isolated_workflow SET payload={payload},state_version=2,transition_hash={hash},auth_version={authVersion}
            WHERE feature_key={feature} AND item_key={Key(item)} AND project_key={Key(scope.ProjectId)} AND actor_key={Key(scope.ActorId)} AND state_version=1
            """,ct);
    internal async Task<long> IncrementAuthorityAsync(CancellationToken ct) =>
        await new ProjectAuthorizationVersionStore(context).TryIncrementAsync(scope.ProjectId,scope.Version.Value,ct)
        ?? throw new InvalidOperationException("Authorization CAS failed.");
    internal static void One(int changed) { if(changed!=1) throw new InvalidOperationException("Candidate write CAS failed."); }
    internal static void Verify(M5WorkflowRow row, Guid item, Guid project, Guid actor,long version,string immutable,string state)
    {
        if(row.ItemKey!=Key(item)||row.ProjectKey!=Key(project)||row.ActorKey!=Key(actor)||row.StateVersion!=version||
           row.CreateHash!=M5Payload.Hash(immutable)||(version==2 && row.TransitionHash!=M5Payload.Hash(state))||
           (version==1 && row.TransitionHash is not null)) throw new InvalidDataException("Candidate receipt integrity failure.");
    }
}
