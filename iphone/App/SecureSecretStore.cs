using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone;

/// <summary>合言葉を iPhone のキーチェーンに置く。</summary>
public sealed class SecureSecretStore : ISecretStore
{
    public Task<string?> GetAsync(string key) => SecureStorage.Default.GetAsync(key);

    public Task SetAsync(string key, string value) => SecureStorage.Default.SetAsync(key, value);

    public void Remove(string key) => SecureStorage.Default.Remove(key);
}
