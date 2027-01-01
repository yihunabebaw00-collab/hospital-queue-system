using Microsoft.AspNetCore.SignalR;

namespace HospitalQueueSystem.Hubs;

public class QueueHub : Hub
{
    public async Task JoinDepartmentGroup(string departmentCode)
    {
        if (!string.IsNullOrWhiteSpace(departmentCode))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"dept-{departmentCode.ToUpperInvariant()}");
        }
    }

    public async Task JoinTicketGroup(string ticketNumber)
    {
        if (!string.IsNullOrWhiteSpace(ticketNumber))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"ticket-{ticketNumber.ToUpperInvariant()}");
        }
    }
}
