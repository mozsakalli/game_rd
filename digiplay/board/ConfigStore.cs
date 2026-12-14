using System.Threading.Tasks;
using M;

namespace Digiplay.Board;

// Sunucu tanimlari (EconomyDefinitions) ve remote config deposu.
public sealed class ConfigStore
{
    readonly BoardClient _client;

    public EconomyDefinitions Definitions { get; private set; }
    public long DefinitionsVersion { get; private set; }
    public string RemoteJson { get; private set; } = "";
    public long RemoteVersion { get; private set; }

    internal ConfigStore(BoardClient client) => _client = client;

    public async Task<bool> LoadAsync()
    {
        var defRes = await _client.RequestAsync<ConfigResult>(Endpoint.ConfigDefinitions,
            new ConfigRequest { Version = DefinitionsVersion });
        if (defRes != null && (defRes.Error == null || defRes.Error == ErrorCode.None))
        {
            if (defRes.Definitions != null) Definitions = defRes.Definitions;
            DefinitionsVersion = defRes.Version;
        }

        var remRes = await _client.RequestAsync<ConfigResult>(Endpoint.ConfigRemote,
            new ConfigRequest { Version = RemoteVersion });
        if (remRes != null && (remRes.Error == null || remRes.Error == ErrorCode.None))
        {
            if (!string.IsNullOrEmpty(remRes.Json)) RemoteJson = remRes.Json;
            RemoteVersion = remRes.Version;
        }
        return Definitions != null;
    }

    internal void Clear()
    {
        Definitions = null;
        DefinitionsVersion = 0;
        RemoteJson = "";
        RemoteVersion = 0;
    }
}
