using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;
using CloudTask.Domain.Users;

namespace CloudTask.UnitTests.Domain;

/// <summary>
/// Text rules shared by every entity: trimmed, required where it matters, and limited to the
/// column size. Tested at the exact boundaries, because off-by-one is where these break.
/// </summary>
public sealed class TextRulesTests
{
    private static readonly Guid Actor = TestData.NewId();

    [Fact]
    public void RequiredText_IsTrimmed_AndAcceptedAtExactlyTheMaximum()
    {
        var title = new string('x', TaskItem.TitleMaxLength);

        var task = TaskItem.Create(TestData.NewProject(), $"  {title}  ", null, TaskPriority.Low, null, Actor, TestData.Now);

        Assert.Equal(title, task.Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void RequiredText_ThatIsBlank_IsRejected(string blank)
    {
        Assert.Throws<DomainException>(() => TaskItem.Create(TestData.NewProject(), blank, null, TaskPriority.Low, null, Actor, TestData.Now));
        Assert.Throws<DomainException>(() => Project.Create(TestData.NewId(), blank, null, Actor, TestData.Now));
        Assert.Throws<DomainException>(() => Organization.Create(blank, "acme", TestData.NewId(), TestData.Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void OptionalText_ThatIsBlank_IsStoredAsNull(string? blank)
    {
        var task = TaskItem.Create(TestData.NewProject(), "Title", blank, TaskPriority.Low, null, Actor, TestData.Now);
        var project = Project.Create(TestData.NewId(), "Name", blank, Actor, TestData.Now);

        Assert.Null(task.Description);
        Assert.Null(project.Description);
    }

    [Fact]
    public void OptionalText_IsTrimmed_AndLimited()
    {
        var atLimit = new string('d', TaskItem.DescriptionMaxLength);

        Assert.Equal("Notes", TaskItem.Create(TestData.NewProject(), "Title", "  Notes ", TaskPriority.Low, null, Actor, TestData.Now).Description);
        Assert.Equal(atLimit, TaskItem.Create(TestData.NewProject(), "Title", atLimit, TaskPriority.Low, null, Actor, TestData.Now).Description);
        Assert.Throws<DomainException>(() => TaskItem.Create(TestData.NewProject(), "Title", atLimit + "d", TaskPriority.Low, null, Actor, TestData.Now));
        Assert.Throws<DomainException>(() => Project.Create(TestData.NewId(), "Name", new string('d', Project.DescriptionMaxLength + 1), Actor, TestData.Now));
    }

    [Theory]
    [InlineData(Organization.SlugMinLength, true)]
    [InlineData(Organization.SlugMaxLength, true)]
    [InlineData(Organization.SlugMaxLength + 1, false)]
    public void Slug_LengthIsLimitedOnBothSides(int length, bool valid)
    {
        var slug = new string('a', length);

        var create = () => Organization.Create("Acme", slug, TestData.NewId(), TestData.Now);

        if (valid)
        {
            Assert.Equal(slug, create().Organization.Slug);
        }
        else
        {
            Assert.Throws<DomainException>(() => create());
        }
    }

    [Fact]
    public void Rename_TrimsTheName_AndRejectsBlankOrTooLongNames()
    {
        var (organization, _) = Organization.Create("Acme", "acme", TestData.NewId(), TestData.Now);

        organization.Rename("  Acme Corp  ");
        Assert.Equal("Acme Corp", organization.Name);

        Assert.Throws<DomainException>(() => organization.Rename("  "));
        Assert.Throws<DomainException>(() => organization.Rename(new string('n', Organization.NameMaxLength + 1)));
        Assert.Equal("Acme Corp", organization.Name);
    }

    [Fact]
    public void Email_IsAcceptedAtExactlyTheMaximumLength_AndRejectedAboveIt()
    {
        const string domain = "@example.com";
        var atLimit = new string('a', User.EmailMaxLength - domain.Length) + domain;

        Assert.Equal(atLimit, User.NormalizeEmail(atLimit));
        Assert.Throws<DomainException>(() => User.NormalizeEmail("a" + atLimit));
    }

    [Fact]
    public void ChangingTheDisplayNameOrPasswordHash_FollowsTheSameRulesAsRegistering()
    {
        var user = User.Register("ana@example.com", "hash-1", "Ana", TestData.Now);

        user.ChangeDisplayName("  Ana García ");
        user.ChangePasswordHash("hash-2");

        Assert.Equal(("Ana García", "hash-2"), (user.DisplayName, user.PasswordHash));
        Assert.Throws<DomainException>(() => user.ChangeDisplayName(" "));
        Assert.Throws<DomainException>(() => user.ChangeDisplayName(new string('n', User.DisplayNameMaxLength + 1)));
        Assert.Throws<DomainException>(() => user.ChangePasswordHash(""));
        Assert.Equal(("Ana García", "hash-2"), (user.DisplayName, user.PasswordHash));
    }
}