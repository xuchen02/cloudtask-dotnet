using CloudTask.Application.Activity;
using CloudTask.Application.Auth;
using CloudTask.Application.Common;
using CloudTask.Application.Organizations;
using CloudTask.Application.Projects;
using CloudTask.Application.Tasks;
using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;

using FluentValidation;

namespace CloudTask.UnitTests.Application;

/// <summary>
/// The 400s of every request type, without HTTP or a database. Each rule is tested at its
/// boundary, and failures must name the field the client sent (camelCase in the response).
/// </summary>
public sealed class RequestValidatorTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(1, 1, true)]
    [InlineData(1, Paging.MaxPageSize, true)]
    [InlineData(0, 20, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, Paging.MaxPageSize + 1, false)]
    public void Paging_PageFromOne_PageSizeUpTo100_BothOptional(int? page, int? pageSize, bool valid)
    {
        Assert.Equal(valid, new ListProjectsValidator().Validate(new ListProjectsQuery(null, page, pageSize)).IsValid);
        Assert.Equal(valid, new EntityActivityValidator().Validate(new EntityActivityQuery(page, pageSize)).IsValid);
        Assert.Equal(valid, new ListActivityValidator().Validate(new ListActivityQuery(null, page, pageSize)).IsValid);
        Assert.Equal(valid, new ListTasksValidator().Validate(Tasks() with { Page = page, PageSize = pageSize }).IsValid);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("me", true)]
    [InlineData("none", true)]
    [InlineData("0193a4f2-7c1e-7d4b-9a6f-2b3c4d5e6f70", true)]
    [InlineData("ME", false)]
    [InlineData("someone", false)]
    [InlineData("", false)]
    public void ListTasks_AssigneeIsAUserId_Me_OrNone(string? assignee, bool valid) =>
        AssertField(new ListTasksValidator(), Tasks() with { AssigneeId = assignee }, nameof(ListTasksQuery.AssigneeId), valid);

    [Theory]
    [InlineData("2027-01-01", "2027-01-31", true)]
    [InlineData("2027-01-31", "2027-01-31", true)]
    [InlineData("2027-02-01", "2027-01-31", false)]
    [InlineData(null, "2027-01-31", true)]
    [InlineData("2027-02-01", null, true)]
    public void ListTasks_DueToCannotBeBeforeDueFrom(string? from, string? to, bool valid) =>
        AssertField(new ListTasksValidator(), Tasks() with { DueFrom = Date(from), DueTo = Date(to) }, nameof(ListTasksQuery.DueTo), valid);

    [Theory]
    [InlineData(ListTasksQuery.SearchMaxLength, true)]
    [InlineData(ListTasksQuery.SearchMaxLength + 1, false)]
    public void ListTasks_SearchIsLimited(int length, bool valid) =>
        AssertField(new ListTasksValidator(), Tasks() with { Search = new string('s', length) }, nameof(ListTasksQuery.Search), valid);

    [Theory]
    [InlineData(null, true)]
    [InlineData("-dueDate,title", true)]
    [InlineData("password", false)]
    [InlineData("title,title", false)]
    public void ListTasks_SortUsesTheWhitelist(string? sort, bool valid) =>
        AssertField(new ListTasksValidator(), Tasks() with { Sort = sort }, nameof(ListTasksQuery.Sort), valid);

    [Fact]
    public void ListTasks_UndefinedStatusesOrPrioritiesAreRejected()
    {
        var validator = new ListTasksValidator();

        Assert.True(validator.Validate(Tasks() with { Status = [TaskItemStatus.Todo, TaskItemStatus.Done], Priority = [TaskPriority.Critical] }).IsValid);
        Assert.Contains(validator.Validate(Tasks() with { Status = [(TaskItemStatus)99] }).Errors, e => e.PropertyName.StartsWith("status", StringComparison.Ordinal));
        Assert.Contains(validator.Validate(Tasks() with { Priority = [(TaskPriority)99] }).Errors, e => e.PropertyName.StartsWith("priority", StringComparison.Ordinal));
        Assert.False(new ListActivityValidator().Validate(new ListActivityQuery((ActivityEntityType)99, null, null)).IsValid);
    }

    [Fact]
    public void UpdateTask_FieldsNotSentAreNotValidated()
    {
        var nothing = new UpdateTaskRequest(default, default, default, default, default);

        Assert.True(new UpdateTaskValidator().Validate(nothing).IsValid);
        Assert.False(nothing.ChangesDetails);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void UpdateTask_ATitleThatIsSent_MustNotBeBlank(string? title)
    {
        var request = new UpdateTaskRequest(new PatchField<string>(title!), default, default, default, default);

        AssertField(new UpdateTaskValidator(), request, "title", valid: false);
    }

    [Fact]
    public void UpdateTask_SentValuesFollowTheSameLimitsAsCreate()
    {
        var validator = new UpdateTaskValidator();
        var tooLong = new UpdateTaskRequest(new PatchField<string>(new string('t', TaskItem.TitleMaxLength + 1)), default, default, default, default);
        var longDescription = new UpdateTaskRequest(default, new PatchField<string?>(new string('d', TaskItem.DescriptionMaxLength + 1)), default, default, default);
        var badEnums = new UpdateTaskRequest(default, default, new PatchField<TaskPriority>((TaskPriority)99), default, new PatchField<TaskItemStatus>((TaskItemStatus)99));
        var clearing = new UpdateTaskRequest(default, new PatchField<string?>(null), default, new PatchField<DateOnly?>(null), default);

        AssertField(validator, tooLong, "title", valid: false);
        AssertField(validator, longDescription, "description", valid: false);
        Assert.Equal(["priority", "status"], validator.Validate(badEnums).Errors.Select(e => e.PropertyName).Order());
        Assert.True(validator.Validate(clearing).IsValid);
        Assert.True(clearing.ChangesDetails);
    }

    [Theory]
    [InlineData("Title", null, true)]
    [InlineData(" ", null, false)]
    [InlineData("Title", TaskPriority.Critical, true)]
    [InlineData("Title", (TaskPriority)99, false)]
    public void CreateTask_NeedsATitle_AndADefinedPriorityIfAny(string title, TaskPriority? priority, bool valid) =>
        Assert.Equal(valid, new CreateTaskValidator().Validate(new CreateTaskRequest(title, null, priority, null)).IsValid);

    [Fact]
    public void AssignTask_MustSayWhoOrNull()
    {
        var validator = new AssignTaskValidator();

        Assert.True(validator.Validate(new AssignTaskRequest(new PatchField<Guid?>(Guid.CreateVersion7()))).IsValid);
        Assert.True(validator.Validate(new AssignTaskRequest(new PatchField<Guid?>(null))).IsValid);
        AssertField(validator, new AssignTaskRequest(default), "userId", valid: false);
    }

    [Theory]
    [InlineData(Role.Viewer, true)]
    [InlineData(Role.Admin, true)]
    [InlineData(Role.Owner, false)]
    [InlineData((Role)99, false)]
    public void Members_CanBeAddedOrChangedToAnyRoleButOwner(Role role, bool valid)
    {
        Assert.Equal(valid, new AddMemberValidator().Validate(new AddMemberRequest("max@example.com", role)).IsValid);
        Assert.Equal(valid, new ChangeMemberRoleValidator().Validate(new ChangeMemberRoleRequest(role)).IsValid);
    }

    [Theory]
    [InlineData("acme", true)]
    [InlineData("ab", false)]
    [InlineData("Acme", false)]
    [InlineData("acme--corp", false)]
    public void CreateOrganization_SlugMatchesTheDomainRule(string slug, bool valid) =>
        AssertField(new CreateOrganizationValidator(), new CreateOrganizationRequest("Acme", slug), "Slug", valid);

    [Fact]
    public void NamesAndTexts_UseTheDomainLimits()
    {
        Assert.True(new UpdateOrganizationValidator().Validate(new UpdateOrganizationRequest(new string('n', Organization.NameMaxLength))).IsValid);
        Assert.False(new UpdateOrganizationValidator().Validate(new UpdateOrganizationRequest(new string('n', Organization.NameMaxLength + 1))).IsValid);
        Assert.True(new ProjectDetailsValidator().Validate(new ProjectDetailsRequest(new string('n', Project.NameMaxLength), new string('d', Project.DescriptionMaxLength))).IsValid);
        Assert.False(new ProjectDetailsValidator().Validate(new ProjectDetailsRequest(new string('n', Project.NameMaxLength + 1), null)).IsValid);
        Assert.False(new ProjectDetailsValidator().Validate(new ProjectDetailsRequest("Name", new string('d', Project.DescriptionMaxLength + 1))).IsValid);
        Assert.False(new ProjectDetailsValidator().Validate(new ProjectDetailsRequest("", null)).IsValid);
    }

    [Theory]
    [InlineData("ana@example.com", "pw", true)]
    [InlineData("not-an-email", "pw", false)]
    [InlineData("ana@example.com", "", false)]
    public void Login_NeedsAnEmailAndAPassword(string email, string password, bool valid) =>
        Assert.Equal(valid, new LoginValidator().Validate(new LoginRequest(email, password)).IsValid);

    [Theory]
    [InlineData(1, true)]
    [InlineData(RefreshValidator.RefreshTokenMaxLength, true)]
    [InlineData(0, false)]
    [InlineData(RefreshValidator.RefreshTokenMaxLength + 1, false)]
    public void RefreshAndLogout_TakeABoundedToken(int length, bool valid)
    {
        var token = new string('t', length);

        Assert.Equal(valid, new RefreshValidator().Validate(new RefreshRequest(token)).IsValid);
        Assert.Equal(valid, new LogoutValidator().Validate(new LogoutRequest(token)).IsValid);
    }

    private static ListTasksQuery Tasks() => new(null, null, null, null, null, null, null, null, null, null);

    private static DateOnly? Date(string? value) => value is null ? null : DateOnly.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Valid, or invalid with an error on exactly that field (case-insensitive: some rules rename it to camelCase).</summary>
    private static void AssertField<T>(IValidator<T> validator, T request, string field, bool valid)
    {
        var result = validator.Validate(request);

        Assert.Equal(valid, result.IsValid);
        Assert.Equal(!valid, result.Errors.Any(e => string.Equals(e.PropertyName, field, StringComparison.OrdinalIgnoreCase)));
    }
}