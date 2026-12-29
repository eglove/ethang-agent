using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace eThangAgent.Storage.ACL.Ef;

/// <summary>The EF Core model over the app-owned SQLite database: one row type per table, and
///     the column, key and index shapes the database already has.
///     <para>THE FTS5 INDEXES ARE NOT IN THIS MODEL. A virtual table cannot be expressed as an
///     entity, and an entity that pretended to be one would make the migration generator create
///     an ordinary table in its place. They belong to the schema the legacy migrator built and
///     are reached with SQL.</para></summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
  /// <summary>Every timestamp column stores the round-trip text this database has always
  ///     written, so a value written by EF is byte-identical to one written by the SQL it
  ///     replaces and years of rows stay ordered by a plain text comparison.</summary>
  /// <param name="configurationBuilder">The pre-convention configuration builder.</param>
  protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
  {
    ArgumentNullException.ThrowIfNull(configurationBuilder);
    _ = configurationBuilder.Properties<DateTimeOffset>().HaveConversion<RoundtripTimestampConverter>();

    // EVERY FOREIGN KEY IN THIS DATABASE IS INDEXED EXPLICITLY, BY A NAMED INDEX THE LEGACY
    // MIGRATIONS CREATED, OR BY ITS PRIMARY KEY. The convention that invents one per foreign key
    // would add an index to workflow_runs that has never existed, and the next generated
    // migration would create it - a second index on a column that is already covered.
    configurationBuilder.Conventions.Remove<ForeignKeyIndexConvention>();
  }

  public DbSet<AgentRow> Agents => Set<AgentRow>();

  public DbSet<AgentEventRow> AgentEvents => Set<AgentEventRow>();

  public DbSet<AgentMessageRow> AgentMessages => Set<AgentMessageRow>();

  public DbSet<BackgroundAgentRow> BackgroundAgents => Set<BackgroundAgentRow>();

  public DbSet<AppPreferenceRow> AppPreferences => Set<AppPreferenceRow>();

  public DbSet<CommandRunRow> CommandRuns => Set<CommandRunRow>();

  public DbSet<FileClaimRow> FileClaims => Set<FileClaimRow>();

  public DbSet<McpDecisionRow> McpDecisions => Set<McpDecisionRow>();

  public DbSet<McpOauthTokenRow> McpOauthTokens => Set<McpOauthTokenRow>();

  public DbSet<McpServerRow> McpServers => Set<McpServerRow>();

  public DbSet<MigrationReportRow> MigrationReports => Set<MigrationReportRow>();

  public DbSet<ModelCatalogCacheRow> ModelCatalogCaches => Set<ModelCatalogCacheRow>();

  public DbSet<RecentWorkspaceRow> RecentWorkspaces => Set<RecentWorkspaceRow>();

  public DbSet<SkillInstallationRow> SkillInstallations => Set<SkillInstallationRow>();

  public DbSet<StateEventRow> StateEvents => Set<StateEventRow>();

  public DbSet<StateKeyRow> StateKeys => Set<StateKeyRow>();

  public DbSet<TransitionRow> Transitions => Set<TransitionRow>();

  public DbSet<WatchdogEventRow> WatchdogEvents => Set<WatchdogEventRow>();

  public DbSet<WorkflowRow> Workflows => Set<WorkflowRow>();

  public DbSet<WorkflowNodeRow> WorkflowNodes => Set<WorkflowNodeRow>();

  public DbSet<WorkflowReviewRow> WorkflowReviews => Set<WorkflowReviewRow>();

  public DbSet<WorkflowRunRow> WorkflowRuns => Set<WorkflowRunRow>();

  public DbSet<WorkflowRunLogRow> WorkflowRunLogs => Set<WorkflowRunLogRow>();

  public DbSet<WorkflowStepRow> WorkflowSteps => Set<WorkflowStepRow>();

  public DbSet<WorkspaceIdentityRow> WorkspaceIdentities => Set<WorkspaceIdentityRow>();

  /// <summary>Maps every table the harness owns onto its row type.</summary>
  /// <param name="modelBuilder">The model being built.</param>
  protected override void OnModelCreating(ModelBuilder modelBuilder)
  {
    ArgumentNullException.ThrowIfNull(modelBuilder);
    ConfigureAgentTables(modelBuilder);
    ConfigureStateTables(modelBuilder);
    ConfigureWorkflowDefinitionTables(modelBuilder);
    ConfigureWorkflowRunTables(modelBuilder);
    ConfigureWorkflowStepTables(modelBuilder);
    ConfigureMcpTables(modelBuilder);
    ConfigureSkillInstallationTable(modelBuilder);
    ConfigureAppTables(modelBuilder);
    ConfigureCommandTables(modelBuilder);
    ConfigureWorkspaceIdentityTable(modelBuilder);
  }

  private static void ConfigureAgentTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<AgentRow>(entity =>
    {
      _ = entity.ToTable("agents");

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.CreatedAt }, "ix_agents_ws_created");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.Attempts).HasColumnName("attempts");
      _ = entity.Property(e => e.CompletedAt).HasColumnName("completed_at");
      _ = entity.Property(e => e.Contract).HasColumnName("contract");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
      _ = entity.Property(e => e.Depth).HasColumnName("depth");
      _ = entity.Property(e => e.FailureReason).HasColumnName("failure_reason");
      _ = entity.Property(e => e.FinalReport).HasColumnName("final_report");
      _ = entity.Property(e => e.Label).HasColumnName("label");
      _ = entity.Property(e => e.ModelUsed).HasColumnName("model_used");
      _ = entity.Property(e => e.ParentId).HasColumnName("parent_id");
      _ = entity.Property(e => e.Phase).HasColumnName("phase");
      _ = entity.Property(e => e.Provider).HasColumnName("provider");
      _ = entity.Property(e => e.Status).HasColumnName("status");
      _ = entity.Property(e => e.TaskPrompt).HasColumnName("task_prompt");
      _ = entity.Property(e => e.Title).HasColumnName("title");
      _ = entity.Property(e => e.PlanMode).HasColumnName("plan_mode");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
    });
    _ = modelBuilder.Entity<BackgroundAgentRow>(entity =>
    {
      _ = entity.ToTable("background_agents");
      _ = entity.HasKey(e => e.AgentSessionId);
      _ = entity.HasIndex(e => e.ParentSessionId, "ix_background_agents_parent");
      _ = entity.Property(e => e.AgentSessionId).HasColumnName("agent_session_id");
      _ = entity.Property(e => e.ParentSessionId).HasColumnName("parent_session_id");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
    });
    _ = modelBuilder.Entity<AgentEventRow>(entity =>
    {
      _ = entity.ToTable("agent_events");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.AgentId).HasColumnName("agent_id");
      _ = entity.Property(e => e.OccurredAt).HasColumnName("occurred_at");
      _ = entity.Property(e => e.PayloadJson).HasColumnName("payload_json");
      _ = entity.Property(e => e.Type).HasColumnName("type");
    });
    _ = modelBuilder.Entity<AgentMessageRow>(entity =>
    {
      _ = entity.HasKey(e => new { e.AgentId, e.Seq });

      _ = entity.ToTable("agent_messages");

      _ = entity.Property(e => e.AgentId).HasColumnName("agent_id");
      _ = entity.Property(e => e.Seq).HasColumnName("seq");
      _ = entity.Property(e => e.Content).HasColumnName("content");
      _ = entity.Property(e => e.MetaJson).HasColumnName("meta_json");
      _ = entity.Property(e => e.Role).HasColumnName("role");
    });
  }

  private static void ConfigureStateTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<StateKeyRow>(entity =>
    {
      _ = entity.HasKey(e => new { e.WorkspaceId, e.Ns, e.Name });

      _ = entity.ToTable("state_keys");

      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
      _ = entity.Property(e => e.Ns).HasColumnName("ns");
      _ = entity.Property(e => e.Name).HasColumnName("name");
      _ = entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
      _ = entity.Property(e => e.Value).HasColumnName("value");
      _ = entity.Property(e => e.Version).HasColumnName("version");
    });
    _ = modelBuilder.Entity<StateEventRow>(entity =>
    {
      _ = entity.ToTable("state_events");

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.Id }, "ix_state_events_ws");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.Kind).HasColumnName("kind");
      _ = entity.Property(e => e.OccurredAt).HasColumnName("occurred_at");
      _ = entity.Property(e => e.PayloadJson).HasColumnName("payload_json");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
    });
    _ = modelBuilder.Entity<TransitionRow>(entity =>
    {
      _ = entity.ToTable("transitions");

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.Status }, "ix_transitions_ws_status");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
      _ = entity.Property(e => e.EvidenceJson).HasColumnName("evidence_json");
      _ = entity.Property(e => e.FromState).HasColumnName("from_state");
      _ = entity.Property(e => e.Status).HasColumnName("status");
      _ = entity.Property(e => e.Summary).HasColumnName("summary");
      _ = entity.Property(e => e.ToState).HasColumnName("to_state");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
    });
  }

  private static void ConfigureWorkflowDefinitionTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<WorkflowRow>(entity =>
    {
      _ = entity.ToTable("workflows");

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.Id }, "ix_workflows_ws");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
      _ = entity.Property(e => e.Description).HasColumnName("description");
      _ = entity.Property(e => e.EvidenceJson).HasColumnName("evidence_json");
      _ = entity.Property(e => e.MaxConcurrency).HasColumnName("max_concurrency");
      _ = entity.Property(e => e.Name).HasColumnName("name");
      _ = entity.Property(e => e.ScriptPath).HasColumnName("script_path");
      _ = entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
      _ = entity.Property(e => e.Version).HasColumnName("version");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
      _ = entity.Property(e => e.Yaml).HasColumnName("yaml");
    });
    _ = modelBuilder.Entity<WorkflowReviewRow>(entity =>
    {
      _ = entity.ToTable("workflow_reviews");

      _ = entity.HasIndex(e => new { e.WorkflowId, e.Id }, "ix_workflow_reviews_workflow");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.BlastRadius).HasColumnName("blast_radius");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
      _ = entity.Property(e => e.FindingsJson).HasColumnName("findings_json");
      _ = entity.Property(e => e.Notes).HasColumnName("notes");
      _ = entity.Property(e => e.RequirementCoverage).HasColumnName("requirement_coverage");
      _ = entity.Property(e => e.ReviewerModel).HasColumnName("reviewer_model");
      _ = entity.Property(e => e.ReviewerSessionId).HasColumnName("reviewer_session_id");
      _ = entity.Property(e => e.StepDesign).HasColumnName("step_design");
      _ = entity.Property(e => e.Testability).HasColumnName("testability");
      _ = entity.Property(e => e.Verdict).HasColumnName("verdict");
      _ = entity.Property(e => e.WorkflowId).HasColumnName("workflow_id");
      _ = entity.Property(e => e.WorkflowVersion).HasColumnName("workflow_version");

      _ = entity.HasOne(d => d.Workflow).WithMany(p => p.WorkflowReviews)
              .HasForeignKey(d => d.WorkflowId)
              .OnDelete(DeleteBehavior.ClientSetNull);
    });
  }

  private static void ConfigureWorkflowRunTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<WorkflowRunRow>(entity =>
    {
      _ = entity.ToTable("workflow_runs");

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.WorkflowId, e.Id }, "ix_workflow_runs_ws_workflow");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.DefinitionVersion).HasColumnName("definition_version");
      _ = entity.Property(e => e.EndedAt).HasColumnName("ended_at");
      _ = entity.Property(e => e.ExitValue).HasColumnName("exit_value");
      _ = entity.Property(e => e.ScriptFingerprint).HasColumnName("script_fingerprint");
      _ = entity.Property(e => e.SessionId).HasColumnName("session_id");
      _ = entity.Property(e => e.StartedAt).HasColumnName("started_at");
      _ = entity.Property(e => e.Status).HasColumnName("status");
      _ = entity.Property(e => e.WorkflowId).HasColumnName("workflow_id");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");

      _ = entity.HasOne(d => d.Workflow).WithMany(p => p.WorkflowRuns)
              .HasForeignKey(d => d.WorkflowId)
              .OnDelete(DeleteBehavior.ClientSetNull);

    });
    _ = modelBuilder.Entity<WorkflowRunLogRow>(entity =>
    {
      _ = entity.ToTable("workflow_run_log");

      _ = entity.HasIndex(e => new { e.RunId, e.Id }, "ix_workflow_run_log_run");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.At).HasColumnName("at");
      _ = entity.Property(e => e.Kind).HasColumnName("kind");
      _ = entity.Property(e => e.RunId).HasColumnName("run_id");
      _ = entity.Property(e => e.StepId).HasColumnName("step_id");
      _ = entity.Property(e => e.Text).HasColumnName("text");

      _ = entity.HasOne(d => d.Run).WithMany(p => p.WorkflowRunLogs)
              .HasForeignKey(d => d.RunId)
              .OnDelete(DeleteBehavior.ClientSetNull);
    });
  }

  private static void ConfigureWorkflowStepTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<WorkflowStepRow>(entity =>
    {
      _ = entity.HasKey(e => new { e.RunId, e.StepId });

      _ = entity.ToTable("workflow_steps");

      _ = entity.HasIndex(e => new { e.RunId, e.Ordinal }, "ix_workflow_steps_ordinal");

      _ = entity.Property(e => e.RunId).HasColumnName("run_id");
      _ = entity.Property(e => e.StepId).HasColumnName("step_id");
      _ = entity.Property(e => e.Detail).HasColumnName("detail");
      _ = entity.Property(e => e.EndedAt).HasColumnName("ended_at");
      _ = entity.Property(e => e.Kind).HasColumnName("kind");
      _ = entity.Property(e => e.Ordinal).HasColumnName("ordinal");
      _ = entity.Property(e => e.StartedAt).HasColumnName("started_at");
      _ = entity.Property(e => e.Status).HasColumnName("status");
      _ = entity.Property(e => e.ValueJson).HasColumnName("value_json");

      _ = entity.HasOne(d => d.Run).WithMany(p => p.WorkflowSteps)
              .HasForeignKey(d => d.RunId)
              .OnDelete(DeleteBehavior.ClientSetNull);
    });
    _ = modelBuilder.Entity<WorkflowNodeRow>(entity =>
    {
      _ = entity.HasKey(e => new { e.RunId, e.ActionId });

      _ = entity.ToTable("workflow_nodes");

      _ = entity.Property(e => e.RunId).HasColumnName("run_id");
      _ = entity.Property(e => e.ActionId).HasColumnName("action_id");
      _ = entity.Property(e => e.Detail).HasColumnName("detail");
      _ = entity.Property(e => e.EndedAt).HasColumnName("ended_at");
      _ = entity.Property(e => e.StartedAt).HasColumnName("started_at");
      _ = entity.Property(e => e.Status).HasColumnName("status");

      _ = entity.HasOne(d => d.Run).WithMany(p => p.WorkflowNodes)
              .HasForeignKey(d => d.RunId)
              .OnDelete(DeleteBehavior.ClientSetNull);
    });
  }

  private static void ConfigureSkillInstallationTable(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<SkillInstallationRow>(entity =>
    {
      _ = entity.ToTable("skill_installations");

      _ = entity.HasIndex(e => new { e.Kind, e.Name, e.WorkspaceId }, "ux_skill_installations_artifact")
              .IsUnique();

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.InstalledAt).HasColumnName("installed_at");
      _ = entity.Property(e => e.InstalledBy).HasColumnName("installed_by");
      _ = entity.Property(e => e.Kind).HasColumnName("kind");
      _ = entity.Property(e => e.Name).HasColumnName("name");
      _ = entity.Property(e => e.Scope).HasColumnName("scope");
      _ = entity.Property(e => e.SourceAddress).HasColumnName("source_address");
      _ = entity.Property(e => e.TargetPath).HasColumnName("target_path");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
    });
  }

  private static void ConfigureMcpTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<McpServerRow>(entity =>
    {
      _ = entity.ToTable("mcp_servers");

      _ = entity.HasIndex(e => e.Name, "ux_mcp_servers_scope_name")
              .HasFilter("workspace_id IS NULL")
              .IsUnique();

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.Name }, "ux_mcp_servers_ws_scope_name")
              .HasFilter("workspace_id IS NOT NULL")
              .IsUnique();

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.ApprovalState).HasColumnName("approval_state");
      _ = entity.Property(e => e.ArgsJson).HasColumnName("args_json");
      _ = entity.Property(e => e.CommandOrUrl).HasColumnName("command_or_url");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
      _ = entity.Property(e => e.EnvJson).HasColumnName("env_json");
      _ = entity.Property(e => e.GateMode)
              .HasDefaultValue("none")
              .HasColumnName("gate_mode");
      _ = entity.Property(e => e.HeadersJson).HasColumnName("headers_json");
      _ = entity.Property(e => e.Name).HasColumnName("name");
      _ = entity.Property(e => e.PinnedVersion).HasColumnName("pinned_version");
      _ = entity.Property(e => e.Transport).HasColumnName("transport");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
    });
    _ = modelBuilder.Entity<McpOauthTokenRow>(entity =>
    {
      _ = entity.ToTable("mcp_oauth_tokens");

      _ = entity.HasIndex(e => e.ServerId, "idx_mcp_oauth_tokens_server");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.AccessToken).HasColumnName("access_token");
      _ = entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
      _ = entity.Property(e => e.RefreshToken).HasColumnName("refresh_token");
      _ = entity.Property(e => e.ServerId).HasColumnName("server_id");

      _ = entity.HasOne(d => d.Server).WithMany(p => p.McpOauthTokens).HasForeignKey(d => d.ServerId);
    });
    _ = modelBuilder.Entity<McpDecisionRow>(entity =>
    {
      _ = entity.ToTable("mcp_decisions");

      _ = entity.HasIndex(e => new { e.ServerId, e.Id }, "idx_mcp_decisions_server");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
      _ = entity.Property(e => e.Decision).HasColumnName("decision");
      _ = entity.Property(e => e.Detail).HasColumnName("detail");
      _ = entity.Property(e => e.ServerId).HasColumnName("server_id");
    });
  }

  private static void ConfigureAppTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<AppPreferenceRow>(entity =>
    {
      _ = entity.HasKey(e => e.Key);

      _ = entity.ToTable("app_preferences");

      _ = entity.Property(e => e.Key).HasColumnName("key");
      _ = entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
      _ = entity.Property(e => e.Value).HasColumnName("value");
    });
    _ = modelBuilder.Entity<RecentWorkspaceRow>(entity =>
    {
      _ = entity.HasKey(e => e.Root);

      _ = entity.ToTable("recent_workspaces");

      _ = entity.HasIndex(e => e.OpenedAt, "ix_recent_workspaces_opened").IsDescending();

      _ = entity.Property(e => e.Root).HasColumnName("root");
      _ = entity.Property(e => e.OpenedAt).HasColumnName("opened_at");
    });
    _ = modelBuilder.Entity<ModelCatalogCacheRow>(entity =>
    {
      _ = entity.HasKey(e => e.Provider);

      _ = entity.ToTable("model_catalog_cache");

      _ = entity.Property(e => e.Provider).HasColumnName("provider");
      _ = entity.Property(e => e.FetchedAt).HasColumnName("fetched_at");
      _ = entity.Property(e => e.PayloadJson).HasColumnName("payload_json");
    });
    _ = modelBuilder.Entity<MigrationReportRow>(entity =>
    {
      _ = entity.HasKey(e => e.MigrationVersion);

      _ = entity.ToTable("migration_reports");

      _ = entity.Property(e => e.MigrationVersion)
              .ValueGeneratedNever()
              .HasColumnName("migration_version");
      _ = entity.Property(e => e.PayloadJson).HasColumnName("payload_json");
      _ = entity.Property(e => e.RecordedAt).HasColumnName("recorded_at");
    });
  }

  private static void ConfigureCommandTables(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<CommandRunRow>(entity =>
    {
      _ = entity.ToTable("command_runs");

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.Id }, "idx_command_runs_ws_id");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.Command).HasColumnName("command");
      _ = entity.Property(e => e.ExitCode).HasColumnName("exit_code");
      _ = entity.Property(e => e.Output).HasColumnName("output");
      _ = entity.Property(e => e.RanAt).HasColumnName("ran_at");
      _ = entity.Property(e => e.TimedOut).HasColumnName("timed_out");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
    });
    _ = modelBuilder.Entity<FileClaimRow>(entity =>
    {
      _ = entity.HasKey(e => new { e.WorkspaceId, e.Path });

      _ = entity.ToTable("file_claims");

      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
      _ = entity.Property(e => e.Path).HasColumnName("path");
      _ = entity.Property(e => e.Expiry).HasColumnName("expiry");
      _ = entity.Property(e => e.SessionId).HasColumnName("session_id");
    });
    _ = modelBuilder.Entity<WatchdogEventRow>(entity =>
    {
      _ = entity.ToTable("watchdog_events");

      _ = entity.HasIndex(e => new { e.AgentId, e.Kind }, "ix_watchdog_events_agent_kind");

      _ = entity.HasIndex(e => new { e.AgentId, e.Kind, e.Detail }, "ix_watchdog_events_coalescing");

      _ = entity.HasIndex(e => e.CreatedAt, "ix_watchdog_events_created");

      _ = entity.HasIndex(e => new { e.WorkspaceId, e.Kind }, "ix_watchdog_events_workspace_kind");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.AgentId).HasColumnName("agent_id");
      _ = entity.Property(e => e.Attempt).HasColumnName("attempt");
      _ = entity.Property(e => e.CreatedAt).HasColumnName("created_at");
      _ = entity.Property(e => e.Detail).HasColumnName("detail");
      _ = entity.Property(e => e.Kind).HasColumnName("kind");
      _ = entity.Property(e => e.LastSeenAt).HasColumnName("last_seen_at");
      _ = entity.Property(e => e.Occurrences)
              .HasDefaultValue(1)
              .HasColumnName("occurrences");
      _ = entity.Property(e => e.RssMb).HasColumnName("rss_mb");
      _ = entity.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
    });
  }

  private static void ConfigureWorkspaceIdentityTable(ModelBuilder modelBuilder)
  {
    _ = modelBuilder.Entity<WorkspaceIdentityRow>(entity =>
    {
      _ = entity.ToTable("workspace_identities");

      _ = entity.Property(e => e.Id).HasColumnName("id");
      _ = entity.Property(e => e.BoundAt).HasColumnName("bound_at");
      _ = entity.Property(e => e.Root).HasColumnName("root");
    });
  }
}
