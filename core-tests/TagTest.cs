using System.Collections.Immutable;
using Newtonsoft.Json;
using XYVR.Core;

namespace core_tests;

[TestFixture]
public class TagTest
{
    [Test]
    public void It_should_refuse_two_tags_with_the_same_name()
    {
        var tags = new TagRepository([]);
        var friends = tags.Create("Friends", null).tag!;
        var other = tags.Create("Other", "#FF0000").tag!;

        Assert.That(other.color, Is.EqualTo("#ff0000"));
        Assert.That(tags.Create("  friends ", null).problem, Is.EqualTo(TagProblem.NameTaken));
        Assert.That(tags.Update(other.guid, "FRIENDS", null).problem, Is.EqualTo(TagProblem.NameTaken));
        Assert.That(tags.Update(friends.guid, "FRIENDS", "").tag!.name, Is.EqualTo("FRIENDS"));
        Assert.That(tags.Tags.Select(tag => tag.name), Is.EqualTo(new[] { "FRIENDS", "Other" }));
    }

    [TestCase("", null, TagProblem.EmptyName)]
    [TestCase("   ", null, TagProblem.EmptyName)]
    [TestCase("a", "red", TagProblem.BadColor)]
    [TestCase("a", "#fff", TagProblem.BadColor)]
    [TestCase("a", "#ff0000; }", TagProblem.BadColor)]
    public void It_should_refuse_bad_values(string name, string? color, TagProblem expected)
    {
        Assert.That(new TagRepository([]).Create(name, color).problem, Is.EqualTo(expected));
    }

    [Test]
    public void It_should_keep_the_order_of_the_tags_of_an_individual_and_expose_tagged_individuals()
    {
        var repository = new IndividualRepository([Individual("1", "a"), Individual("2", "b")]);

        Assert.That(repository.GetByGuid("1").isExposed, Is.False);
        repository.SetTags("1", ["y", "x", "y"]);
        Assert.That(repository.GetByGuid("1").tags, Is.EqualTo(new[] { "y", "x" }));
        Assert.That(repository.GetByGuid("1").isExposed, Is.True);

        repository.SetTags("1", []);
        Assert.That(repository.GetByGuid("1").tags, Is.Empty);
        Assert.That(repository.GetByGuid("1").isExposed, Is.False);
    }

    [Test]
    public void It_should_carry_tags_through_merging_separating_and_deleting()
    {
        var repository = new IndividualRepository([Individual("1", "a"), Individual("2", "b")]);
        repository.SetTags("1", ["x", "y"]);
        repository.SetTags("2", ["z", "x"]);

        repository.FusionIndividuals(repository.GetByGuid("1"), repository.GetByGuid("2"));
        Assert.That(repository.GetByGuid("1").tags, Is.EqualTo(new[] { "x", "y", "z" }));

        repository.DesolidarizeIndividualAccounts(repository.GetByGuid("1"));
        Assert.That(repository.Individuals.Select(it => string.Join("", it.tags)), Is.EqualTo(new[] { "xyz", "xyz" }));

        Assert.That(repository.RemoveTagFromEveryone("y").Count, Is.EqualTo(2));
        Assert.That(repository.Individuals.Select(it => string.Join("", it.tags)), Is.EqualTo(new[] { "xz", "xz" }));
    }

    [Test]
    public void It_should_read_individuals_saved_before_tags_existed()
    {
        var read = JsonConvert.DeserializeObject<ImmutableIndividual>("""{"guid": "1", "displayName": "a"}""")!;
        Assert.That(read.tags.IsDefault, Is.False);
        Assert.That(read.tags, Is.Empty);
    }

    private static ImmutableIndividual Individual(string guid, string account) => new()
    {
        guid = guid,
        displayName = account,
        accounts =
        [
            new ImmutableAccount
            {
                guid = guid, namedApp = NamedApp.VRChat, qualifiedAppName = "vrchat", inAppIdentifier = account,
                inAppDisplayName = account, allDisplayNames = ImmutableArray.Create(account)
            }
        ]
    };
}
