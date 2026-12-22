using System.Text;
using Skini.Common;
using Skini.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Skini.Tests;

public sealed class RulesTests
{
    [Theory]
    [InlineData("hello")]
    [InlineData("Перенос\nстроки")]
    public void Text_accepts_meaningful_content(string body)
        => Rules.Entry(new CreateEntryRequest(EntryKind.Text, body));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Empty_text_is_rejected(string body)
        => Assert.Equal(400, Assert.Throws<DomainException>(() => Rules.Entry(new(EntryKind.Text, body))).StatusCode);

    [Fact]
    public void Text_limit_counts_UTF8_bytes()
    {
        var exact = new string('я', 32768);
        Assert.Equal(65536, Encoding.UTF8.GetByteCount(exact));
        Rules.Entry(new(EntryKind.Text, exact));
        Assert.Throws<DomainException>(() => Rules.Entry(new(EntryKind.Text, exact + "я")));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,test")]
    [InlineData("/relative")]
    [InlineData("https://example.org/a b")]
    public void Unsafe_or_relative_links_are_rejected(string link)
        => Assert.Throws<DomainException>(() => Rules.Entry(new(EntryKind.Link, link)));

    [Theory]
    [InlineData("https://example.org/path?q=1")]
    [InlineData("http://localhost:5080/swagger")]
    public void Absolute_web_links_are_accepted(string link) => Rules.Entry(new(EntryKind.Link, link));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2)]
    public void Unsupported_lifetime_is_rejected(int hours)
        => Assert.Throws<DomainException>(() => Rules.Expiry(hours, DateTime.UtcNow));

    [Fact]
    public void Login_is_normalized_and_role_cannot_be_arbitrary()
    {
        Assert.Equal("student_1", Rules.Login(" STUDENT_1 "));
        Assert.Throws<DomainException>(() => Rules.Login("ab"));
        Assert.Throws<DomainException>(() => Rules.Role((UserRole)99));
        Assert.Throws<DomainException>(() => Rules.Password("short"));
    }
}
