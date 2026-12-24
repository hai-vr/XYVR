using System.Runtime.InteropServices;
using Newtonsoft.Json;
using XYVR.Core;
using XYVR.Scaffold;

namespace XYVR.UI.Backend;

[ComVisible(true)]
public interface IAppBFF
{
    string GetAppVersion();
    string GetAllExposedIndividualsOrderedByContact();
    Task FusionIndividuals(string toDesolidarize, string toDestroy);
    Task DesolidarizeIndividuals(string toDesolidarize);
    void OpenLink(string url);
    Task AssignProfileIllustration(string data);
    string GetTags();
    Task<string> CreateTag(string name, string color);
    Task<string> UpdateTag(string guid, string name, string color);
    Task DeleteTag(string guid);
    Task SetIndividualTags(string individualGuid, string tagGuidsJson);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public class AppBFF : IAppBFF
{
    private readonly AppLifecycle _appLifecycle;
    private readonly JsonSerializerSettings _serializer;
    // Several tag operations can be requested in a row, and two of them must not write the same file at once.
    private readonly SemaphoreSlim _tagLock = new(1, 1);

    public AppBFF(AppLifecycle appLifecycle)
    {
        _appLifecycle = appLifecycle;
        _serializer = BFFUtils.NewSerializer();
    }

    public string GetAppVersion()
    {
        return VERSION.version;
    }

    public void OpenLink(string url)
    {
        var isHttp = url.ToLowerInvariant().StartsWith("https://") || url.ToLowerInvariant().StartsWith("http://");
        if (!isHttp)
        {
            XYVRLogging.WriteLine(this, $"Refusing to open link: {url}");
            return;
        }

        Scaffolding.DANGER_OpenUrl(url);
    }

    public string GetAllExposedIndividualsOrderedByContact() => BFFUtils.LogErrors(this, () =>
    {
        var live = _appLifecycle.LiveStatusMonitoring;
        
        var responseObj = _appLifecycle.IndividualRepository.Individuals
            .Where(individual => individual.isExposed)
            .OrderByDescending(individual => individual.isAnyContact)
            .Select(individual => FrontIndividual.FromCore(individual, live, _appLifecycle.ProfileIllustrationRepository))
            .ToList();
        
        return JsonConvert.SerializeObject(responseObj, Formatting.None, _serializer);
    });

    public async Task FusionIndividuals(string toDesolidarize, string toDestroy) => await BFFUtils.LogErrors(this, async () =>
    {
        XYVRLogging.WriteLine(this, $"Fusion individuals was called: {toDesolidarize}, {toDestroy}");
        if (toDesolidarize == toDestroy) throw new ArgumentException("Cannot fusion an Individual with itself");

        var to = _appLifecycle.IndividualRepository.GetByGuid(toDesolidarize);
        var beingDestroyed = _appLifecycle.IndividualRepository.GetByGuid(toDestroy);
        _appLifecycle.IndividualRepository.FusionIndividuals(to, beingDestroyed);
        await Scaffolding.SaveRepository(_appLifecycle.IndividualRepository);
    });

    public async Task DesolidarizeIndividuals(string toDesolidarize) => await BFFUtils.LogErrors(this, async () =>
    {
        XYVRLogging.WriteLine(this, $"Desolidarize was called: {toDesolidarize}");

        var individual = _appLifecycle.IndividualRepository.GetByGuid(toDesolidarize);
        if (individual.accounts.Length <= 1) return;

        _appLifecycle.IndividualRepository.DesolidarizeIndividualAccounts(individual);
        await Scaffolding.SaveRepository(_appLifecycle.IndividualRepository);
    });

    public async Task AssignProfileIllustration(string data) => await BFFUtils.LogErrors(this, async () =>
    {
        var profileIllustration = JsonConvert.DeserializeObject<ProfileIllustrationRequest>(data);
        XYVRLogging.WriteLine(this, $"Assign profile illustration was called: {profileIllustration.individualGuid}");

        // This is just to check that it exists
        _ = _appLifecycle.IndividualRepository.GetByGuid(profileIllustration.individualGuid);

        var byteData = Convert.FromBase64String(profileIllustration.file.base64Content);
        await _appLifecycle.ProfileIllustrationRepository.AssignIllustration(profileIllustration.individualGuid, byteData);
        await Scaffolding.SaveProfileIllustrationStorage(_appLifecycle.ProfileIllustrationRepository.SerializeStorage());

        // The UI only requests illustrations of individuals that have one, so it needs to know about the new one.
        var individual = _appLifecycle.IndividualRepository.GetByGuid(profileIllustration.individualGuid);
        await _appLifecycle.SendEventToReact(FrontEvents.EventForIndividualUpdated, FrontIndividual.FromCore(individual, _appLifecycle.LiveStatusMonitoring, _appLifecycle.ProfileIllustrationRepository));
    });

    public string GetTags() => BFFUtils.LogErrors(this, () => JsonConvert.SerializeObject(_appLifecycle.TagRepository.Tags, Formatting.None, _serializer));

    public async Task<string> CreateTag(string name, string color) => await WithTagLock(async () =>
        await SaveTagsIfChanged(_appLifecycle.TagRepository.Create(name, color)));

    public async Task<string> UpdateTag(string guid, string name, string color) => await WithTagLock(async () =>
        await SaveTagsIfChanged(_appLifecycle.TagRepository.Update(guid, name, color)));

    public async Task DeleteTag(string guid) => await WithTagLock(async () =>
    {
        if (!_appLifecycle.TagRepository.Delete(guid)) return "";

        // Individuals are saved first: a tag that nobody has is harmless, unlike a reference to a tag that is gone.
        var affected = _appLifecycle.IndividualRepository.RemoveTagFromEveryone(guid);
        if (affected.Count > 0) await Scaffolding.SaveRepository(_appLifecycle.IndividualRepository);
        await SaveAndSendTags();
        foreach (var individual in affected) await SendIndividual(individual);
        return "";
    });

    public async Task SetIndividualTags(string individualGuid, string tagGuidsJson) => await WithTagLock(async () =>
    {
        var requested = JsonConvert.DeserializeObject<string[]>(tagGuidsJson) ?? [];
        var existing = _appLifecycle.TagRepository.Tags.Select(tag => tag.guid).ToHashSet();
        var individual = _appLifecycle.IndividualRepository.SetTags(individualGuid, requested.Where(existing.Contains));
        await Scaffolding.SaveRepository(_appLifecycle.IndividualRepository);
        await SendIndividual(individual);
        return "";
    });

    private async Task<string> WithTagLock(Func<Task<string>> inner) => await BFFUtils.LogErrors(this, async () =>
    {
        await _tagLock.WaitAsync();
        try
        {
            return await inner();
        }
        finally
        {
            _tagLock.Release();
        }
    });

    private async Task<string> SaveTagsIfChanged(TagResult result)
    {
        if (result.problem == TagProblem.None) await SaveAndSendTags();
        return JsonConvert.SerializeObject(result, Formatting.None, _serializer);
    }

    private async Task SaveAndSendTags()
    {
        await Scaffolding.SaveTags(_appLifecycle.TagRepository);
        await _appLifecycle.SendEventToReact(FrontEvents.EventForTagsUpdated, _appLifecycle.TagRepository.Tags);
    }

    private async Task SendIndividual(ImmutableIndividual individual) => await _appLifecycle.SendEventToReact(FrontEvents.EventForIndividualUpdated,
        FrontIndividual.FromCore(individual, _appLifecycle.LiveStatusMonitoring, _appLifecycle.ProfileIllustrationRepository));
}

public class ProfileIllustrationRequest
{
    public string individualGuid;
    public ProfileIllustrationFile file;
}

public class ProfileIllustrationFile
{
    public string name;
    public long size;
    public string type;
    public long lastModified;
    public string base64Content;
}