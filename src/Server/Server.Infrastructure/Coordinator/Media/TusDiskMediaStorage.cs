using Server.Application.Abstractions.Media;
using tusdotnet.Stores;
using tusdotnet.Stores.FileIdProviders;

namespace Server.Infrastructure.Coordinator.Media;

public sealed class TusDiskMediaStorage : IMediaStorage
{
    private readonly string _directory;

    public TusDiskStore Store { get; }

    public TusDiskMediaStorage(string directory)
    {
        Directory.CreateDirectory(directory);
        _directory = directory;
        Store = new TusDiskStore(directory, false, TusDiskBufferSize.Default, new GuidFileIdProvider("n"));
    }

    public async Task<Stream?> OpenReadAsync(string id, CancellationToken cancellationToken = default)
    {
        var file = await Store.GetFileAsync(id, cancellationToken);
        return file == null ? null : await file.GetContentAsync(cancellationToken);
    }

    public async Task<bool> CopyAsync(string id, string copyId, CancellationToken cancellationToken = default)
    {
        if (!await Store.FileExistAsync(id, cancellationToken))
            return false;

        // The store keeps the content under the id. What it keeps next to it is only for an upload under way
        await Task.Run(() => File.Copy(Path.Combine(_directory, id), Path.Combine(_directory, copyId)), cancellationToken);
        return true;
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        if (await Store.FileExistAsync(id, cancellationToken))
            await Store.DeleteFileAsync(id, cancellationToken);
    }
}
