using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;

namespace Saddlebag.Core.Sync;

/// <summary>Tells a dropped or missing connection (worth retrying quietly) from a real fault.</summary>
public static class NetworkErrors
{
    public static bool IsTransient(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                // A wrong password or a refused certificate won't fix itself.
                case MailKit.Security.AuthenticationException:
                case System.Security.Authentication.AuthenticationException:
                case MissingPasswordException: // includes "sign in with Microsoft again"
                    return false;
                case SocketException:
                case TimeoutException:
                case HttpRequestException:
                case OperationCanceledException: // a timeout (our own cancel is handled before this)
                case ServiceNotConnectedException:
                case ImapProtocolException: // "the server unexpectedly disconnected"
                    return true;
            }
        }
        return false;
    }
}
