using HospitalQueueSystem.Data;
using HospitalQueueSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace HospitalQueueSystem.Services;

/// <summary>
/// Actually enforces RolePermission.IsGranted rows configured by SuperAdmin.
/// </summary>
public class PermissionService
{
    private readonly ApplicationDbContext _db;

    public PermissionService(ApplicationDbContext db) => _db = db;

    public async Task<bool> IsGrantedAsync(UserRole role, string permissionKey)
    {
        // SuperAdmin always retains governance access to avoid accidental self-lockout
        if (role == UserRole.SuperAdmin && permissionKey == "AssignRolePermissions")
            return true;

        var perm = await _db.RolePermissions
            .AsNoTracking()
            .FirstOrDefaultAsync(rp => rp.Role == role && rp.PermissionKey == permissionKey);

        // If a permission row has not been seeded yet, default allow to prevent breaking core workflows
        return perm?.IsGranted ?? true;
    }
}
