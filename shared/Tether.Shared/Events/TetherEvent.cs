<<<<<<< HEAD
namespace Tether.Shared.Events
{
    public enum TetherEventType
    {
        PHONE_CONNECTED,
        PHONE_DISCONNECTED,
        PHONE_UNLOCKED,
        PHONE_LOCKED,
        PANIC_TRIGGERED,
        PANIC_CLEARED,
        RECOVERY_STARTED,
        RECOVERY_COMPLETED,
        RECOVERY_FAILED,
        TRUST_DEGRADED,
        TRUST_RESTORED,
        TRUST_LOST,
        OVERLAY_ENABLED,
        OVERLAY_DISABLED,
        AUTH_SUCCESS,
        AUTH_FAILURE,
        LOCK_WORKSTATION,
        PROVISION_PHONE,
        PAIRING_REQUESTED,
        PAIRING_DECISION,
        PAIRING_INVALIDATED,
        FORGET_PHONE,
        TELEMETRY_SYNC_REQUESTED,
        FILE_TRANSFER_REQUESTED,
        FILE_TRANSFER_PROGRESS,
        FILE_TRANSFER_COMPLETED,
        FILE_TRANSFER_FAILED,
        FILE_TRANSFER_CANCELLED,
        FILE_TRANSFER_CANCEL_REQUESTED,
        FILE_TRANSFER_ENQUEUE_REQUESTED,
        FS_DB_SYNC_REQUESTED,
        HARDWARE_SYNC_REQUESTED,
        VAULT_UPDATE
    }

    public class TetherEvent
    {
        public TetherEventType EventType { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string? Source { get; set; }
        public string? PayloadJson { get; set; }
    }
}
=======
namespace Tether.Shared.Events
{
    public enum TetherEventType
    {
        PHONE_CONNECTED,
        PHONE_DISCONNECTED,
        PHONE_UNLOCKED,
        PHONE_LOCKED,
        PANIC_TRIGGERED,
        PANIC_CLEARED,
        RECOVERY_STARTED,
        RECOVERY_COMPLETED,
        RECOVERY_FAILED,
        TRUST_DEGRADED,
        TRUST_RESTORED,
        TRUST_LOST,
        OVERLAY_ENABLED,
        OVERLAY_DISABLED,
        AUTH_SUCCESS,
        AUTH_FAILURE,
        LOCK_WORKSTATION,
        PROVISION_PHONE,
        PAIRING_REQUESTED,
        PAIRING_DECISION,
        PAIRING_INVALIDATED,
        FORGET_PHONE,
        TELEMETRY_SYNC_REQUESTED,
        FILE_TRANSFER_REQUESTED,
        FILE_TRANSFER_PROGRESS,
        FILE_TRANSFER_COMPLETED,
        FILE_TRANSFER_FAILED,
        FILE_TRANSFER_CANCELLED,
        FILE_TRANSFER_CANCEL_REQUESTED,
        FILE_TRANSFER_ENQUEUE_REQUESTED,
        FS_DB_SYNC_REQUESTED,
        HARDWARE_SYNC_REQUESTED,
        VAULT_UPDATE,
        SHUTDOWN_INITIATED,
        RESTART_INITIATED,
        POWER_EVENT_DETECTED
    }

    public class TetherEvent
    {
        public TetherEventType EventType { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string? Source { get; set; }
        public string? PayloadJson { get; set; }
        public string? SessionId { get; set; }
        public long SequenceNumber { get; set; }
    }
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
