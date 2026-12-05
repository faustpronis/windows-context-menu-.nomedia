using System;
using FolderTools.Core;

namespace FolderTools.App
{
    /// <summary>Resolved, process-only connection parameters for one ordered SFTP endpoint.</summary>
    internal sealed class SftpEndpointProfile
    {
        public SftpEndpointProfile(SftpEndpoint endpoint, string username, string password, string remotePath)
        {
            Endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
            Username = username ?? string.Empty;
            Password = password ?? string.Empty;
            RemotePath = remotePath ?? string.Empty;
        }

        public SftpEndpoint Endpoint { get; }
        public string Username { get; }
        public string Password { get; }
        public string RemotePath { get; }

        public string DisplayName => Endpoint.Host + ":" + Endpoint.Port;
    }
}
