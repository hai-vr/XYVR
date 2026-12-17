using System.Text;
using XYVR.Core;

namespace core_tests;

[TestFixture]
public class XYVRFilesTest
{
    private string _folder = null!;
    private string _file = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), $"xyvr-files-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_folder);
        _file = Path.Combine(_folder, "data.json");
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_folder, true);
    }

    [Test]
    public async Task It_should_create_the_file()
    {
        await XYVRFiles.WriteAllTextSafelyAsync(_file, "new", Encoding.UTF8);

        Assert.That(File.ReadAllText(_file), Is.EqualTo("new"));
        Assert.That(Directory.GetFiles(_folder), Is.EqualTo(new[] { _file }));
    }

    [Test]
    public async Task It_should_replace_the_file_without_leaving_the_temporary_file()
    {
        File.WriteAllText(_file, "a much longer old content");

        await XYVRFiles.WriteAllTextSafelyAsync(_file, "new", Encoding.UTF8);

        Assert.That(File.ReadAllText(_file), Is.EqualTo("new"));
        Assert.That(Directory.GetFiles(_folder), Is.EqualTo(new[] { _file }));
    }

    [Test]
    public void It_should_keep_the_old_file_when_the_write_fails()
    {
        File.WriteAllText(_file, "old");
        // A folder where the temporary file should go makes the write fail, as a full disk would.
        Directory.CreateDirectory($"{_file}.tmp");

        Assert.That(async () => await XYVRFiles.WriteAllTextSafelyAsync(_file, "new", Encoding.UTF8), Throws.InstanceOf<Exception>());

        Assert.That(File.ReadAllText(_file), Is.EqualTo("old"));
    }

    [Test]
    public async Task It_should_keep_the_permissions_of_the_file()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("Unix permissions only");

        File.WriteAllText(_file, "old");
        File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        await XYVRFiles.WriteAllTextSafelyAsync(_file, "new", Encoding.UTF8);

        Assert.That(File.GetUnixFileMode(_file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }
}
