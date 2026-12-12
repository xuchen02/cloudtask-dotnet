using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;

using FluentValidation;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Application.Projects;

public sealed record ProjectResponse(
    Guid Id, string Name, string? Description, bool IsArchived, Guid CreatedBy, DateTimeOffset CreatedAt)
{
    public static ProjectResponse From(Project project) =>
        new(project.Id, project.Name, project.Description, project.IsArchived, project.CreatedBy, project.CreatedAt);
}

/// <summary>Body for create and update. <c>description: null</c> clears the description.</summary>
public sealed record ProjectDetailsRequest(string Name, string? Description);

public sealed class ProjectDetailsValidator : AbstractValidator<ProjectDetailsRequest>
{
    public ProjectDetailsValidator()
    {
        RuleFor(r => r.Name).NotEmpty().MaximumLength(Project.NameMaxLength);
        RuleFor(r => r.Description).MaximumLength(Project.DescriptionMaxLength);
    }
}

public sealed record ListProjectsQuery(bool? IncludeArchived, int? Page, int? PageSize);

public sealed class ListProjectsValidator : AbstractValidator<ListProjectsQuery>
{
    public ListProjectsValidator() => this.AddPagingRules(q => q.Page, q => q.PageSize);
}

/// <summary>Members and above create projects; the creator is recorded and an activity entry is written.</summary>
public sealed class CreateProjectHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public async Task<ProjectResponse> HandleAsync(ProjectDetailsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Member);

        var project = Project.Create(tenant.OrganizationId, request.Name, request.Description, tenant.UserId, clock.GetUtcNow());
        db.Projects.Add(project);
        await db.SaveChangesAsync(cancellationToken);

        return ProjectResponse.From(project);
    }
}

public sealed class ListProjectsHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<PagedResponse<ProjectResponse>> HandleAsync(ListProjectsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        tenant.EnsureResolved();

        var projects = db.Projects.AsNoTracking();
        if (query.IncludeArchived != true)
        {
            projects = projects.Where(p => !p.IsArchived);
        }

        // Name for humans, Id as tie-breaker so paging is stable.
        return await projects
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new ProjectResponse(p.Id, p.Name, p.Description, p.IsArchived, p.CreatedBy, p.CreatedAt))
            .ToPagedAsync(query.Page, query.PageSize, cancellationToken);
    }
}

public sealed class GetProjectHandler(IAppDbContext db, ITenantContext tenant)
{
    public async Task<ProjectResponse> HandleAsync(Guid projectId, CancellationToken cancellationToken)
    {
        tenant.EnsureResolved();
        return ProjectResponse.From(await FindAsync(db.Projects.AsNoTracking(), projectId, cancellationToken));
    }

    /// <summary>The tenant filter already hides other organizations' projects, so they are simply "not found".</summary>
    internal static async Task<Project> FindAsync(IQueryable<Project> projects, Guid projectId, CancellationToken cancellationToken) =>
        await projects.SingleOrDefaultAsync(p => p.Id == projectId, cancellationToken)
            ?? throw new NotFoundException("Project not found.");
}

public sealed class UpdateProjectHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public async Task<ProjectResponse> HandleAsync(Guid projectId, ProjectDetailsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenant.EnsureRoleAtLeast(Role.Member);

        var project = await GetProjectHandler.FindAsync(db.Projects, projectId, cancellationToken);
        if (project.IsArchived)
        {
            throw new ConflictException("The project is archived and cannot be modified.");
        }

        project.UpdateDetails(request.Name, request.Description, tenant.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        return ProjectResponse.From(project);
    }
}

/// <summary>Admins archive projects (never delete them). Idempotent.</summary>
public sealed class ArchiveProjectHandler(IAppDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public async Task HandleAsync(Guid projectId, CancellationToken cancellationToken)
    {
        tenant.EnsureRoleAtLeast(Role.Admin);

        var project = await GetProjectHandler.FindAsync(db.Projects, projectId, cancellationToken);
        project.Archive(tenant.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }
}