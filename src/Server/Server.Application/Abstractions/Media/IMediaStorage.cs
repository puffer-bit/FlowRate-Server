namespace Server.Application.Abstractions.Media;

public interface IMediaStorage
{
    Task<Stream?> OpenReadAsync(string id, CancellationToken cancellationToken = default);

    /// <returns>False when there is no such file.</returns>
    Task<bool> CopyAsync(string id, string copyId, CancellationToken cancellationToken = default);

    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
}
