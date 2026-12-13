// MatCloud.Contract 1.32.0 – a copy from MatCloud, do not edit here
using System.Net.Http.Json;
using MatCloud.Contract.Store;

namespace MatCloud.Contract;

public sealed partial class MatCloudClient
{
    /// <summary>MatLauncher: a ticket for the store (<see cref="StoreContract.Ticket"/>).</summary>
    public Task<StoreTicket> RequestStoreTicketAsync(StoreTicketRequest request, CancellationToken ct) =>
        SendAsync<StoreTicket>(HttpMethod.Post, StoreContract.Ticket, JsonContent.Create(request, options: CloudContract.Json), RequestTimeout, ct);
}
