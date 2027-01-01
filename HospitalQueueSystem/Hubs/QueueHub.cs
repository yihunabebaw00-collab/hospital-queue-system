using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace HospitalQueueSystem.Hubs;

/// <summary>
/// Scoped SignalR Hub so private notifications, patient names, and staff alerts
/// never leak to unauthenticated clients or the public waiting-room TV board.
/// </summary>
public class QueueHub : Hub
{
    public const string PublicDisplayGroup = "display-board";
    public const string AuthenticatedGroup = "authenticated";

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.Identity?.IsAuthenticated == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, AuthenticatedGroup);

            var role = Context.User.FindFirstValue(ClaimTypes.Role);
            if (!string.IsNullOrWhiteSpace(role))
                await Groups.AddToGroupAsync(Context.ConnectionId, $"role-{role}");

            var userId = Context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrWhiteSpace(userId))
                await Groups.AddToGroupAsync(Context.ConnectionId, $"user-{userId}");
        }

        await base.OnConnectedAsync();
    }

    public async Task JoinDisplayBoard(string? departmentCode = null)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, PublicDisplayGroup);
        if (!string.IsNullOrWhiteSpace(departmentCode))
            await Groups.AddToGroupAsync(Context.ConnectionId, $"dept-{departmentCode.Trim().ToUpperInvariant()}");
    }

    public async Task JoinDepartmentGroup(string departmentCode)
    {
        if (!string.IsNullOrWhiteSpace(departmentCode))
            await Groups.AddToGroupAsync(Context.ConnectionId, $"dept-{departmentCode.Trim().ToUpperInvariant()}");
    }

    public async Task JoinTicketGroup(string ticketNumber)
    {
        if (Context.User?.Identity?.IsAuthenticated != true)
            return;

        if (!string.IsNullOrWhiteSpace(ticketNumber))
            await Groups.AddToGroupAsync(Context.ConnectionId, $"ticket-{ticketNumber.Trim().ToUpperInvariant()}");
    }
}
