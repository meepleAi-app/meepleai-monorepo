namespace Api.Services;

/// <summary>
/// #5384: the stored push subscription points outside the browser push services
/// (<see cref="Api.SharedKernel.Infrastructure.Http.WebPushEndpointPolicy"/>), so nothing was sent. A type of its own so
/// it stays out of the send's catch-all and a caller cannot mistake it for a delivery failure: the test route clears
/// the subscription and answers 409; a caller that forgets to catch it fails loudly instead of sending.
/// </summary>
/// <remarks>
/// It carries no endpoint: the endpoint was written by the user and may name an internal host.
/// </remarks>
internal sealed class PushEndpointNotAllowedException : InvalidOperationException
{
    public PushEndpointNotAllowedException()
        : base("The push subscription's endpoint is not a browser push service endpoint; nothing was sent.")
    {
    }
}
