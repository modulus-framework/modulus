namespace Modulus.EntityFrameworkCore;

using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulus.Core.Abstractions;
using Modulus.Core.Abstractions.DataProtection;
using Modulus.Core.Abstractions.Domain;
using Modulus.Core.Abstractions.Entities;
using Modulus.Core.Abstractions.Exceptions;
using Modulus.Core.Null;
using Modulus.EntityFrameworkCore.Abstractions;
using Modulus.EntityFrameworkCore.ChangeHistory;
using Modulus.EntityFrameworkCore.DataProtection;
using Modulus.EntityFrameworkCore.ModelBuilding;
using Modulus.Events;
using Modulus.Events.Abstractions;
using Modulus.Outbox.Abstractions;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

/// <summary>
/// Base DbContext for all Modulus modules.
/// Extend this and set TablePrefix to isolate your module tables.
/// </summary>
public abstract class ModuleDbContext(
    DbContextOptions options,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    DomainEventDispatcher dispatcher,
    IServiceProvider sp,
    TimeProvider? time = null)
    : DbContext(options), IUnitOfWork
{
    /// <summary>Prefix applied to all table names. e.g. "cat_"</summary>
    protected abstract string TablePrefix { get; }

    private readonly TimeProvider _clock = time ?? TimeProvider.System;
    private ICurrentDataScope? _dataScope;

    /// <summary>
    /// The organizational data scope for the current request, read by the org-scope
    /// query filter. Resolved lazily from this context's request container; falls
    /// back to <see cref="NullCurrentDataScope"/> (unrestricted, filter is a no-op)
    /// when organizational scoping is not configured. Referenced through the
    /// executing context so EF Core re-evaluates it per query — the same seam
    /// <c>currentTenant</c> uses — never frozen into the cached model.
    /// </summary>
    private ICurrentDataScope DataScope
        => _dataScope ??= sp.GetService<ICurrentDataScope>() ?? NullCurrentDataScope.Instance;

    /// <summary>
    /// The ambient tenant as the database session should see it, read by the isolation interceptors
    /// (session context, raw-SQL guard) at the moment a connection opens or a command runs.
    /// </summary>
    internal Isolation.TenantSession TenantSession => Isolation.TenantSession.From(currentTenant);

    /// <summary>The request container this context was created in.</summary>
    internal IServiceProvider ContextServices => sp;

    // Outbox rows were saved inside an explicit transaction; the poller is woken when it commits.
    private bool _outboxSignalPending;

    // ── IUnitOfWork ───────────────────────────────────────────────
    public Task<int> CommitAsync(CancellationToken ct = default)
        => SaveChangesAsync(ct);

    // ── SaveChanges sync override ──────────────────────────────────
    // Intentionally not implemented: all framework guarantees (audit fields,
    // soft-delete conversion, outbox enqueueing, domain event dispatch) require
    // async execution. Calling sync SaveChanges bypasses all of them, risking
    // data loss (Remove() becomes hard DELETE) and silent event loss.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
        => throw new NotSupportedException(
            "ModuleDbContext requires SaveChangesAsync(). " +
            "Sync SaveChanges() bypasses audit fields, soft-delete conversion, " +
            "and outbox enqueueing. Call SaveChangesAsync() instead.");

    public override int SaveChanges()
        => throw new NotSupportedException(
            "ModuleDbContext requires SaveChangesAsync(). " +
            "Sync SaveChanges() bypasses audit fields, soft-delete conversion, " +
            "and outbox enqueueing. Call SaveChangesAsync() instead.");

    // ── SaveChangesAsync override ─────────────────────────────────
    // NOTE: the (bool, CancellationToken) overload is the one overridden, because
    // it is the single funnel every other EF entry point routes through —
    // SaveChangesAsync(ct) calls SaveChangesAsync(true, ct) on the base class.
    // Overriding only SaveChangesAsync(ct) would leave
    // SaveChangesAsync(acceptAllChangesOnSuccess, ct) inherited and unguarded, so
    // any caller using that overload would silently bypass audit fields,
    // soft-delete conversion, outbox enqueueing and domain-event dispatch.
    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken ct = default)
    {
        // Every ChangeTracker.Entries() call below would otherwise run change detection again (about seven passes per
        // save). Detect once, work from that snapshot, and let the base SaveChanges detect the edits made meanwhile.
        ChangeTracker.DetectChanges();
        var autoDetect = ChangeTracker.AutoDetectChangesEnabled;
        ChangeTracker.AutoDetectChangesEnabled = false;
        IReadOnlyList<IDomainEvent> domainEvents;
        var enqueuedOutbox = false;
        try
        {
            ApplyAuditFields();
            EnsureExtensionFieldsDeclared();

            // After ApplyAuditFields: soft-deletes have been converted Deleted →
            // Modified by then, so a soft-delete rotates the stamp like any other
            // update instead of slipping past the concurrency check.
            ApplyConcurrencyStamps();

            // Feature packages add their own rows (journals, feeds) to this unit of work, so they commit with the writes.
            foreach (var contributor in sp.GetServices<Saving.IModuleSaveContributor>())
                contributor.OnSaving(this, currentTenant.IsHost ? null : currentTenant.TenantId);

            domainEvents = CollectDomainEvents();

            // Enqueue integration events to this context's outbox table BEFORE
            // SaveChanges so the outbox row(s) participate in the same DB
            // transaction as the domain writes — closing the dual-write gap.
            // We add directly to THIS context's Set<OutboxMessage>() so rows are
            // always written by the context that owns the domain data (never a
            // last-registered context in multi-module apps). The outbox is
            // opt-in: only enqueue when AddOutbox was called (IOutboxWriter is
            // registered).
            if (sp.GetService<IOutboxWriter>() is not null)
            {
                var correlationId = sp.GetService<ICorrelationContext>()?.CorrelationId;
                var causationId = sp.GetService<ICausationIdContext>()?.CausationId;
                var serializer = sp.GetRequiredService<IMessageSerializer>();
                foreach (var integrationEvent in domainEvents
                             .OfType<IIntegrationEvent>())
                {
                    enqueuedOutbox = true;
                    Set<OutboxMessage>().Add(OutboxRowFactory.Create(
                        integrationEvent,
                        currentTenant.TenantId ?? Guid.Empty,
                        GetType().Name.Replace("DbContext", string.Empty),
                        correlationId,
                        serializer,
                        causationId));
                }
            }

        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }

        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);

        // When an explicit transaction is active (e.g., wrapped by TransactionBehavior),
        // defer dispatch until after the transaction commits. This preserves the
        // documented "domain events fire after commit" semantics and prevents handlers
        // from observing or affecting uncommitted state. When no explicit transaction
        // is present, dispatch immediately (after the implicit transaction commits).
        if (enqueuedOutbox)
        {
            // Wake the poller once the rows are visible: now, or when the explicit transaction commits.
            if (Database.CurrentTransaction is null)
                sp.GetService<IOutboxSignal>()?.Notify();
            else
                _outboxSignalPending = true;
        }

        if (Database.CurrentTransaction is not null)
        {
            var queue = sp.GetRequiredService<IDeferredDomainEventQueue>();
            queue.Enqueue(domainEvents);
        }
        else
        {
            // The implicit transaction has committed; a failing handler is
            // logged, not thrown, so the caller does not see an error for a write
            // that was kept.
            await DispatchAfterCommitAsync(domainEvents, ct);
        }

        return result;
    }

    // ── Deferred event drain (invoked by the transaction interceptor) ──
    /// <summary>
    /// Drains and dispatches the domain events that <see cref="SaveChangesAsync"/>
    /// deferred while an explicit transaction was active. Invoked by
    /// <see cref="Transactions.DeferredDomainEventTransactionInterceptor"/> the
    /// moment the context's transaction commits — this is what makes the
    /// "dispatch after commit" guarantee hold for <em>manual</em> transactions
    /// (Begin/Commit outside the mediator pipeline), which nothing else drains.
    /// TransactionBehavior's post-commit drain calls the same queue and becomes
    /// a no-op here, so events dispatch exactly once.
    /// </summary>
    internal async Task DrainDeferredDomainEventsAsync(CancellationToken ct)
    {
        if (_outboxSignalPending)
        {
            _outboxSignalPending = false;
            sp.GetService<IOutboxSignal>()?.Notify();
        }

        var queue = sp.GetService<IDeferredDomainEventQueue>();
        if (queue is null) return;

        // A mediator unit holds dispatch while it runs and drains after its
        // transactions are disposed; draining here would run handlers inside
        // CommitAsync, where this context's finished transaction is still current.
        if (queue.IsDispatchHeld) return;

        var events = queue.DequeueAll();
        if (events.Count == 0) return;

        // EF still reports the committed transaction as current while its commit
        // callback runs. Detach it so a handler that writes through this context
        // starts its own unit instead of using the completed transaction.
        if (Database.CurrentTransaction is not null)
            Database.UseTransaction(null);

        await DispatchAfterCommitAsync(events, ct);
    }

    private async Task DispatchAfterCommitAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct)
    {
        var failures = await dispatcher.DispatchAfterCommitAsync(events, ct);
        if (failures.Count == 0) return;

        var logger = sp.GetService<ILogger<ModuleDbContext>>();
        foreach (var failure in failures)
            logger?.LogError(failure,
                "A domain event handler failed after the {Context} transaction committed; the write was kept.",
                GetType().Name);
    }

    /// <summary>
    /// Discards all deferred domain events without dispatching them. Invoked by
    /// the transaction interceptor on rollback: events whose writes were rolled
    /// back must never fire, and clearing the queue here also stops a rolled
    /// back unit's events from leaking into a later, unrelated commit that
    /// shares the same DI scope.
    /// </summary>
    internal void ClearDeferredDomainEvents()
    {
        _outboxSignalPending = false;
        sp.GetService<IDeferredDomainEventQueue>()?.DequeueAll();
    }

    // ── Model configuration ───────────────────────────────────────
    /// <summary>
    /// On .NET 10 with PostgreSQL, a Guid key the application does not set is generated as Guid v7, so it sorts by creation
    /// time and works as a keyset key. Other providers and targets keep their own generation.
    /// </summary>
    private void ConfigureGuidKeys(ModelBuilder mb)
    {
        if (Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL")
            return;

        foreach (var entity in mb.Model.GetEntityTypes().ToList())
        {
            var key = entity.FindPrimaryKey();
            if (key is not { Properties.Count: 1 })
                continue;

            var property = key.Properties[0];
            if (property.ClrType != typeof(Guid)
                || property.ValueGenerated == Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never
                || property.GetValueGeneratorFactory() is not null)
                continue;

            mb.Entity(entity.ClrType).Property(property.Name).HasValueGenerator<GuidV7ValueGenerator>();
        }
    }

    /// <summary>
    /// Registers the step that protects the model once it is complete. An override must call the base method.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new IsolationConvention(this));
    }

    protected override void OnModelCreating(ModelBuilder mb)
    {
        base.OnModelCreating(mb);
        _modelBuilder = mb;

        // Feature packages (Inbox, …) contribute entity mappings through this
        // seam — before prefixing so their tables get the module prefix.
        foreach (var contributor in sp.GetServices<IModuleModelContributor>())
            contributor.Contribute(mb);

        ConfigureOutbox(mb);
        ConfigureEntityChangeHistory(mb);
        ConfigureConcurrencyTokens(mb);
        ConfigureGuidKeys(mb);
        mb.UseModulusExtraProperties();
        ApplyTablePrefix(mb);
        ApplyQueryFilters(mb);
        ApplyPersonalDataEncryption(mb);
    }

    private ModelBuilder? _modelBuilder;

    // The query filters this context has set, to tell them from a filter a module set afterwards.
    private readonly Dictionary<Type, LambdaExpression> _appliedFilters = [];

    // A module configures its entities after base.OnModelCreating: a HasQueryFilter there replaces the tenant and
    // soft-delete filter, and an entity first mapped there never received one. Both are put right when the model is done.
    private sealed class IsolationConvention(ModuleDbContext context) : IModelFinalizingConvention
    {
        public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> conventionContext)
        {
            if (context._modelBuilder is not { } mb)
                return;

            ConfigureConcurrencyTokens(mb);
            context.ApplyQueryFilters(mb);
        }
    }

    /// <summary>
    /// Attaches the encrypting value converter to every
    /// <see cref="ProtectedPersonalDataAttribute"/> string property when an
    /// <see cref="IPersonalDataProtector"/> is registered (i.e. the app called
    /// <c>AddModulusPersonalDataProtection</c>). Without one this is a no-op and
    /// marked columns stay plaintext, so encryption is a strictly opt-in capability.
    /// </summary>
    private void ApplyPersonalDataEncryption(ModelBuilder mb)
    {
        if (sp.GetService<IPersonalDataProtector>() is { } protector)
            mb.UseModulusPersonalDataEncryption(protector);
    }

    /// <summary>
    /// Maps the <see cref="OutboxMessage"/> entity so that outbox rows share
    /// the module's DbContext and participate in the same transaction.
    /// Configured before <see cref="ApplyTablePrefix"/> so the table gets the
    /// module prefix (e.g. <c>cat_outbox_messages</c>).
    /// </summary>
    private static void ConfigureOutbox(ModelBuilder mb)
    {
        mb.Entity<OutboxMessage>(b =>
        {
            b.ToTable("outbox_messages");
            b.HasKey(x => x.Id);
            b.Property(x => x.MessageType).HasMaxLength(500).IsRequired();
            b.Property(x => x.Payload).IsRequired();
            b.Property(x => x.ModuleName).HasMaxLength(100);
            b.HasIndex(x => new { x.ProcessedAt, x.LockedUntil, x.RetryCount });
            b.HasIndex(x => new { x.ProcessedAt, x.CreatedAt });
            b.HasIndex(x => x.TenantId);
        });
    }

    /// <summary>
    /// Maps the <see cref="EntityChange"/> entity for field-level audit history.
    /// Configured before <see cref="ApplyTablePrefix"/> so the table gets the
    /// module prefix (e.g. <c>cat_entity_changes</c>).
    /// </summary>
    private static void ConfigureEntityChangeHistory(ModelBuilder mb)
    {
        mb.Entity<EntityChange>(b =>
        {
            b.ToTable("entity_changes");
            b.HasKey(x => x.Id);
            b.Property(x => x.EntityName).HasMaxLength(255).IsRequired();
            b.Property(x => x.EntityKey).HasMaxLength(500).IsRequired();
            b.Property(x => x.PropertyName).HasMaxLength(255).IsRequired();
            b.Property(x => x.ChangedBy).HasMaxLength(255).IsRequired();
            b.Property(x => x.Operation).HasMaxLength(20).IsRequired();
            b.HasIndex(x => new { x.EntityName, x.EntityKey, x.ChangedAt });
            b.HasIndex(x => new { x.TenantId, x.ChangedAt });
            b.HasIndex(x => x.CorrelationId);
        });
    }

    // ── Private helpers ───────────────────────────────────────────
    /// <summary>
    /// Marks <c>ConcurrencyStamp</c> as an EF concurrency token on every entity
    /// that implements <see cref="IHasConcurrencyStamp"/>. The stamp is
    /// auto-generated on insert and compared on update — a concurrent overwrite
    /// produces a <c>DbUpdateConcurrencyException</c> which the framework's
    /// <c>GlobalExceptionHandler</c> translates to 409 Conflict.
    /// </summary>
    private static void ConfigureConcurrencyTokens(ModelBuilder mb)
    {
        foreach (var entity in mb.Model.GetEntityTypes())
        {
            if (!typeof(IHasConcurrencyStamp).IsAssignableFrom(entity.ClrType))
                continue;

            var property = entity.FindProperty(nameof(IHasConcurrencyStamp.ConcurrencyStamp));
            if (property is not null)
                property.IsConcurrencyToken = true;
        }

        // The company id is a concurrency token too, so every UPDATE and DELETE of a tenant-owned row carries
        // "AND TenantId = @original" in its WHERE clause. An entity attached by id (new Note { Id = x, TenantId = mine }
        // with State = Modified) can then only ever touch a row that really belongs to that company: a foreign row matches
        // nothing and the save fails with a concurrency exception instead of overwriting or re-stamping it. No schema change.
        foreach (var entity in mb.Model.GetEntityTypes())
        {
            if (entity.BaseType is null && typeof(IHasTenantId).IsAssignableFrom(entity.ClrType)
                && entity.FindProperty(nameof(IHasTenantId.TenantId)) is { } tenantId)
                tenantId.IsConcurrencyToken = true;
        }
    }

    private void ApplyTablePrefix(ModelBuilder mb)
    {
        foreach (var entity in mb.Model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (table is not null && !table.StartsWith(TablePrefix,
                    StringComparison.OrdinalIgnoreCase))
                entity.SetTableName(TablePrefix + table);
        }
    }

    /// <summary>
    /// Registers global query filters. EF Core allows only ONE anonymous query filter per
    /// entity, so the applicable layers — soft-delete
    /// (<see cref="ISoftDelete"/>), tenant isolation (<see cref="IHasTenantId"/>),
    /// and organizational scope (<see cref="IHasOrgUnit"/>) — are AND-combined into a
    /// single predicate (see <see cref="SetCombinedFilter{T}"/>). An entity may
    /// implement any subset; each layer it opts into is applied without dropping the
    /// others.
    ///
    /// Each layer's sub-predicate captures its service FIELD (<c>currentTenant</c>,
    /// <c>DataScope</c>) — never a local value — so EF Core re-evaluates it against
    /// the executing DbContext on every query. Capturing a value
    /// (<c>var tid = currentTenant.TenantId</c>) would freeze it into the cached
    /// model — the first request's context would then gate every subsequent request,
    /// a silent cross-tenant / cross-scope leak.
    ///
    /// Every layer is <b>fail-closed</b>. Tenant: a row is visible only when the
    /// context is the host (<see cref="ICurrentTenant.IsHost"/> — multi-tenancy off,
    /// or an explicit <c>Change(null)</c> scope) OR its tenant id matches a
    /// <i>resolved</i> tenant; an unresolved tenant sees nothing. Org scope: a row is
    /// visible only when the principal is unrestricted
    /// (<see cref="ICurrentDataScope.IsUnrestricted"/> — scoping off, or the bypass
    /// grant) OR its org unit is within the principal's resolved scope; an
    /// unauthenticated or unplaced principal (once scoping is configured) sees
    /// nothing. Seeing all tenants / all units requires a deliberate privileged scope.
    /// </summary>
    private static readonly Type[] FilterMarkers = [typeof(ISoftDelete), typeof(IHasTenantId), typeof(IHasOrgUnit)];

    private void ApplyQueryFilters(ModelBuilder mb)
    {
        foreach (var entity in mb.Model.GetEntityTypes())
        {
            var clr = entity.ClrType;
            if (!FilterMarkers.Any(m => m.IsAssignableFrom(clr)))
                continue;

            // EF Core takes a query filter on the root of a hierarchy only; the root's filter already reaches the derived types. A marker
            // a derived type has and its root lacks would go unfiltered, so that is refused when the model is built.
            if (entity.BaseType is not null)
            {
                var root = entity.GetRootType().ClrType;
                var missing = FilterMarkers.Where(m => m.IsAssignableFrom(clr) && !m.IsAssignableFrom(root)).ToList();
                if (missing.Count > 0)
                {
                    throw new InvalidOperationException(
                        $"'{clr.Name}' has {string.Join(", ", missing.Select(m => m.Name))} but its root '{root.Name}' does not, so the tenant or "
                        + "soft-delete filter would not apply. Put the marker on the root type.");
                }
                continue;
            }

            typeof(ModuleDbContext)
                .GetMethod(nameof(SetCombinedFilter), BindingFlags.NonPublic | BindingFlags.Instance)!
                .MakeGenericMethod(clr)
                .Invoke(this, [mb]);
        }
    }

    /// <summary>
    /// AND-combines the row-filter layers the entity opts into into the single query
    /// filter EF Core permits. Each sub-predicate is a compiler-generated lambda
    /// whose context-rooted closures EF re-evaluates per query; only the entity
    /// parameter is unified (<see cref="Combine{T}"/>), so each layer's fail-closed
    /// semantics are preserved exactly. Property access goes through
    /// <see cref="EF.Property{TProperty}(object, string)"/> so a single
    /// <c>where T : class</c> method serves every marker combination without an
    /// interface constraint.
    /// </summary>
    private void SetCombinedFilter<T>(ModelBuilder mb) where T : class
    {
        Expression<Func<T, bool>>? filter = null;

        if (typeof(ISoftDelete).IsAssignableFrom(typeof(T)))
            filter = Combine(filter, e => !EF.Property<bool>(e, nameof(ISoftDelete.IsDeleted)));

        if (typeof(IHasTenantId).IsAssignableFrom(typeof(T)))
            filter = Combine(filter, e =>
                currentTenant.IsHost
                || (currentTenant.TenantId != null
                    && EF.Property<Guid>(e, nameof(IHasTenantId.TenantId)) == currentTenant.TenantId));

        if (typeof(IHasOrgUnit).IsAssignableFrom(typeof(T)))
            filter = Combine(filter, e =>
                DataScope.IsUnrestricted
                || DataScope.OrgUnitIds.Contains(EF.Property<Guid>(e, nameof(IHasOrgUnit.OrgUnitId))));

        if (filter is null)
            return;

        var entity = mb.Entity<T>().Metadata;
        var declared = entity.GetDeclaredQueryFilters();

        // Named filters cannot be mixed with an anonymous one, so the isolation filter is named beside them.
        if (declared.Any(f => f.Key is not null))
        {
            entity.SetQueryFilter("Modulus", filter);
            return;
        }

        // The module's own filter narrows the isolation filter; it never replaces it.
        if (declared.SingleOrDefault()?.Expression is Expression<Func<T, bool>> current)
        {
            if (_appliedFilters.TryGetValue(typeof(T), out var applied) && ReferenceEquals(applied, current))
                return;
            filter = Combine(current, filter);
        }

        _appliedFilters[typeof(T)] = filter;
        mb.Entity<T>().HasQueryFilter(filter);
    }

    /// <summary>
    /// AND-combines two entity predicates, rebinding the right lambda onto the
    /// left's parameter so the compiler-generated context closures on both sides are
    /// left intact (only the entity parameter is unified).
    /// </summary>
    private static Expression<Func<T, bool>> Combine<T>(
        Expression<Func<T, bool>>? left, Expression<Func<T, bool>> right)
    {
        if (left is null) return right;
        var parameter = left.Parameters[0];
        var rebound = new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(left.Body, rebound), parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == from ? to : base.VisitParameter(node);
    }

    /// <summary>
    /// Rotates <see cref="IHasConcurrencyStamp.ConcurrencyStamp"/> on every
    /// inserted or modified entity.
    /// <para>
    /// <b>This is required, not decorative.</b> EF Core only self-populates
    /// concurrency tokens that are <i>value-generated by the store</i> (SQL
    /// Server <c>rowversion</c>). A plain <c>string</c> token marked
    /// <c>IsConcurrencyToken</c> by <see cref="ConfigureConcurrencyTokens"/> is
    /// the application's to maintain: without this rotation the stamp keeps its
    /// initial value forever, so the generated <c>WHERE ConcurrencyStamp = @p</c>
    /// always matches, no <c>DbUpdateConcurrencyException</c> is ever raised, and
    /// the framework's 409 Conflict mapping is unreachable — the entity looks
    /// protected while lost updates pass through silently.
    /// </para>
    /// <para>
    /// Assigning the entity property sets EF's <i>current</i> value only; the
    /// <i>original</i> value loaded from the database (or supplied by a
    /// disconnected client) is what EF puts in the concurrency predicate, which
    /// is exactly the desired check.
    /// </para>
    /// </summary>
    private void ApplyConcurrencyStamps()
    {
        foreach (var entry in ChangeTracker.Entries<IHasConcurrencyStamp>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
                entry.Entity.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        }
    }

    /// <summary>
    /// Refuses a save that stores an extension value under a key no catalog declares (A7-3). Only a key whose value is new
    /// or changed is checked, so existing values on an entity keep saving after an unrelated edit. The error names the key,
    /// never the value.
    /// </summary>
    private void EnsureExtensionFieldsDeclared()
    {
        var catalog = sp.GetService<IExtensionFieldCatalog>() ?? NullExtensionFieldCatalog.Instance;
        List<string>? undeclared = null;

        foreach (var entry in ChangeTracker.Entries<IHasExtraProperties>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;

            var original = entry.State == EntityState.Added
                ? null
                : entry.Property(nameof(IHasExtraProperties.ExtraProperties)).OriginalValue as Dictionary<string, string?>;
            foreach (var (name, value) in entry.Entity.ExtraProperties)
            {
                if (original is not null && original.TryGetValue(name, out var before) && before == value)
                    continue;

                if (catalog.Find(entry.Metadata.ClrType, name) is null)
                    (undeclared ??= []).Add($"{nameof(IHasExtraProperties.ExtraProperties)}: '{name}' is not a declared extension field");
            }
        }

        if (undeclared is not null)
            throw new ValidationException(undeclared);
    }

    /// <summary>True when a foreign key of <paramref name="child"/> names the key of one of the soft-deleted parents.</summary>
    private static bool FollowsSoftDeletedParent(EntityEntry child, IReadOnlyList<EntityEntry> softDeleted)
    {
        foreach (var fk in child.Metadata.GetForeignKeys())
        {
            foreach (var parent in softDeleted)
            {
                if (fk.PrincipalEntityType != parent.Metadata)
                    continue;

                var matches = fk.Properties.Zip(fk.PrincipalKey.Properties).All(pair =>
                    Equals(child.Property(pair.First.Name).CurrentValue, parent.Property(pair.Second.Name).CurrentValue));
                if (matches)
                    return true;
            }
        }

        return false;
    }

    private void ApplyAuditFields()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var user = currentUser.UserName ?? "system";

        // Soft-delete first so the audit loop below stamps UpdatedAt/UpdatedBy
        // on the soft-deleted row (which transitions Deleted→Modified).
        var softDeleted = new List<EntityEntry>();
        foreach (var entry in ChangeTracker.Entries<ISoftDelete>()
            .Where(e => e.State == EntityState.Deleted))
        {
            entry.State = EntityState.Modified;
            entry.Entity.IsDeleted = true;
            entry.Entity.DeletedAt = now;
            entry.Entity.DeletedBy = user;
            softDeleted.Add(entry);
        }

        // EF Core marked the children of a removed parent Deleted (the cascade). The soft delete keeps the parent's row, so its children
        // keep theirs. A child that points at a soft-deleted parent goes back to Unchanged, including one removed in the same save: an
        // explicit hard delete of that child needs HardDelete.Allow, not a soft delete of its parent.
        if (softDeleted.Count > 0)
        {
            foreach (var child in ChangeTracker.Entries()
                .Where(e => e.State == EntityState.Deleted && e.Entity is not ISoftDelete)
                .ToList())
            {
                if (FollowsSoftDeletedParent(child, softDeleted))
                    child.State = EntityState.Unchanged;
            }
        }

        foreach (var entry in ChangeTracker.Entries<IAuditableEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
                entry.Entity.CreatedBy = user;
            }
            if (entry.State is EntityState.Added
                             or EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
                entry.Entity.UpdatedBy = user;
            }
        }

        // Capture field-level changes for audited entities
        var changeHistoryWriter = sp.GetService<IEntityChangeHistoryWriter>();
        if (changeHistoryWriter is not null)
        {
            var correlation = sp.GetService<ICorrelationContext>();
            changeHistoryWriter.CaptureChanges(
                this,
                ChangeTracker.Entries().ToList(),
                user,
                correlation?.CorrelationId);
        }

        // Auto-stamp TenantId on newly added entities when a resolved tenant
        // is in scope.  Host-context inserts (IsHost = true) skip this — they
        // represent cross-tenant / global data that must NOT carry a tenant
        // id.  Entity code that explicitly sets TenantId before SaveChanges
        // is also safe: the guard only fires when the value is still Guid.Empty.
        if (!currentTenant.IsHost && currentTenant.TenantId is { } tenantId)
        {
            foreach (var entry in ChangeTracker.Entries<IHasTenantId>()
                         .Where(e => e.State == EntityState.Added
                                     && e.Entity.TenantId == default))
            {
                entry.Entity.TenantId = tenantId;
            }
        }

        GuardCrossTenantWrites();
    }

    /// <summary>
    /// Write-side twin of the tenant query filter. Outside the host context a unit of work may
    /// only insert, update or delete rows of the ambient tenant: an insert stamped with another
    /// tenant's id, a change to an existing row's <c>TenantId</c>, or an update/delete of a row
    /// carrying another tenant's id throws <see cref="CrossTenantWriteException"/>. With no tenant
    /// resolved, only rows without a tenant (<see cref="Guid.Empty"/>) may be written.
    /// </summary>
    private void GuardCrossTenantWrites()
    {
        if (currentTenant.IsHost)
            return;

        var current = currentTenant.TenantId;
        foreach (var entry in ChangeTracker.Entries<IHasTenantId>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;

            var owner = entry.Entity.TenantId;
            if (entry.State != EntityState.Added)
            {
                // The row's stored tenant is the original value; a changed TenantId is a move.
                var original = entry.Property(nameof(IHasTenantId.TenantId)).OriginalValue is Guid o ? o : owner;
                if (original != owner)
                    throw new CrossTenantWriteException(entry.Metadata.ClrType.Name, original, current);
            }

            if (owner != Guid.Empty && owner != current)
                throw new CrossTenantWriteException(entry.Metadata.ClrType.Name, owner, current);

            // A tenant-less owner on an existing row inside a company can only be an entity attached by id: rows loaded
            // through the tenant filter carry their company's id. Its UPDATE/DELETE would be keyed on the id alone.
            if (entry.State != EntityState.Added && owner == Guid.Empty && current is not null)
                throw new CrossTenantWriteException(entry.Metadata.ClrType.Name, owner, current);
        }
    }

    private IReadOnlyList<IDomainEvent> CollectDomainEvents()
    {
        var aggregates = ChangeTracker
            .Entries<IAggregateRoot>()
            .Select(e => e.Entity)
            .Where(a => a.DomainEvents.Count > 0)
            .ToList();

        var events = aggregates
            .SelectMany(a => a.DomainEvents)
            .ToList();

        aggregates.ForEach(a => a.ClearDomainEvents());
        return events;
    }
}
