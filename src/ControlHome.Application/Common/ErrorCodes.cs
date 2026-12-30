using ControlHome.Automation;

namespace ControlHome.Application.Common;

/// <summary>
/// Stable, dotted error codes carried in the ProblemDetails <c>code</c> extension. The SPA maps each one to the i18n key
/// <c>errors.&lt;code&gt;</c>, so never rename a code; add a new one instead.
/// </summary>
public static class ErrorCodes
{
    // Request edge and framework-level failures
    public const string RequestNotFound = "request.not_found";
    public const string RequestInvalid = "request.invalid";
    public const string RequestMethodNotAllowed = "request.method_not_allowed";
    public const string RequestRateLimited = "request.rate_limited";
    public const string RequestCrossOrigin = "request.cross_origin";
    public const string RequestMissingHeader = "request.missing_header";
    public const string RequestNetworkDenied = "request.network_denied";
    public const string RequestHostDenied = "request.host_denied";
    public const string RequestConflict = "request.conflict";
    public const string RequestTooLarge = "request.too_large";
    public const string ValidationFailed = "validation.failed";
    public const string InternalError = "internal.error";

    // Database
    public const string DbUnavailable = "db.unavailable";
    public const string DbAlreadyConfigured = "db.already_configured";
    public const string DbConnectionFailed = "db.connection_failed";
    public const string DbCreateDenied = "db.create_denied";
    public const string DbMigrationFailed = "db.migration_failed";
    public const string DbMigrationsPending = "db.migrations_pending";
    public const string SqlVersionUnsupported = "sql.version_unsupported";
    public const string SqlCompatibilityUnsupported = "sql.compatibility_unsupported";

    // First-run setup
    public const string SetupInvalidCode = "setup.invalid_code";
    public const string SetupAlreadyCompleted = "setup.already_completed";
    public const string SetupNotCompleted = "setup.not_completed";

    // Authentication
    public const string AuthRequired = "auth.required";
    public const string AuthForbidden = "auth.forbidden";
    public const string AuthInvalidCredentials = "auth.invalid_credentials";
    public const string AuthLockedOut = "auth.locked_out";
    public const string AuthDisabled = "auth.disabled";
    public const string AuthPasswordIncorrect = "auth.password_incorrect";
    public const string AuthResetInvalid = "auth.reset_invalid";

    // User administration
    public const string UsersNotFound = "users.not_found";
    public const string UsersLastAdmin = "users.last_admin";
    public const string UsersCannotDeleteSelf = "users.cannot_delete_self";
    public const string UsersDuplicateUserName = "users.duplicate_username";

    // Floors and rooms
    public const string FloorsNotFound = "floors.not_found";
    public const string FloorsConcurrency = "floors.concurrency";

    /// <summary>A floor with devices placed on it cannot be deleted (take them off the plan first).</summary>
    public const string FloorsNotEmpty = "floors.not_empty";
    public const string RoomsNotFound = "rooms.not_found";

    // Devices on the floor plans
    public const string PlacementsNotFound = "placements.not_found";

    // Floor-plan geometry: field errors (e.g. errors["rooms[2].polygon"]) of a validation.failed problem
    public const string GeometryTooFewPoints = "geometry.too_few_points";
    public const string GeometryTooManyPoints = "geometry.too_many_points";
    public const string GeometrySelfIntersecting = "geometry.self_intersecting";
    public const string GeometryOutOfBounds = "geometry.out_of_bounds";
    public const string GeometryZeroArea = "geometry.zero_area";

    // Uploaded files
    public const string FilesNotFound = "files.not_found";
    public const string FilesUnsupportedType = "files.unsupported_type";
    public const string FilesTooLarge = "files.too_large";
    public const string FilesInvalidImage = "files.invalid_image";

    // Devices and integrations
    public const string DevicesNotFound = "devices.not_found";

    /// <summary>Field error of a device replace: a device cannot replace itself.</summary>
    public const string DevicesReplaceSame = "devices.replace_same";

    /// <summary>A device replace would silently drop "Ask for the safety PIN": the new device has no control that takes it over.</summary>
    public const string DevicesReplaceLosesPin = "devices.replace_loses_pin";
    public const string EndpointsNotFound = "endpoints.not_found";

    /// <summary>Not a camera, or the camera has no picture right now.</summary>
    public const string CamerasNoSnapshot = "cameras.no_snapshot";

    /// <summary>Not a camera, or its connector has no live stream for it.</summary>
    public const string CamerasNoStream = "cameras.no_stream";

    /// <summary>Live view is not set up on this server (no go2rtc restreamer configured: <c>Cameras:Go2Rtc</c>).</summary>
    public const string CamerasLiveDisabled = "cameras.live_disabled";

    /// <summary>The restreamer (go2rtc) cannot be reached or refused the stream.</summary>
    public const string CamerasLiveUnavailable = "cameras.live_unavailable";

    /// <summary>Too many live views are open on this server right now.</summary>
    public const string CamerasLiveBusy = "cameras.live_busy";

    /// <summary>The live-view endpoint was not opened as a WebSocket.</summary>
    public const string RequestWebSocketRequired = "request.websocket_required";
    public const string IntegrationsNotFound = "integrations.not_found";

    // Commands: 400 commands.invalid_arguments carries field errors errors["arguments.<key>"] with the commands.argument_* codes
    public const string CommandsInvalidArguments = "commands.invalid_arguments";
    public const string CommandsArgumentRequired = "commands.argument_required";
    public const string CommandsArgumentUnknown = "commands.argument_unknown";
    public const string CommandsArgumentInvalidType = "commands.argument_invalid_type";
    public const string CommandsArgumentOutOfRange = "commands.argument_out_of_range";
    public const string CommandsArgumentNotOnStep = "commands.argument_not_on_step";
    public const string CommandsArgumentNotAllowed = "commands.argument_not_allowed";
    public const string CommandsArgumentTooLong = "commands.argument_too_long";

    // Commands: request failures (ProblemDetails) and CommandStatus failure codes (hub)
    public const string CommandsUnsupported = "commands.unsupported";
    public const string CommandsDuplicate = "commands.duplicate";
    public const string CommandsGateClosed = "commands.gate_closed";
    public const string CommandsUnavailable = "commands.unavailable";
    public const string CommandsRefused = "commands.refused";
    public const string CommandsTimedOut = "commands.timed_out";
    public const string CommandsFailed = "commands.failed";

    /// <summary>A newer command for the same control replaced it before it was sent (a note in a run, not a failure).</summary>
    public const string CommandsSuperseded = "commands.superseded";

    /// <summary>Hub CommandStatus: the device reported a state that means the command did not happen (e.g. a jammed lock).</summary>
    public const string CommandsNotConfirmed = "commands.not_confirmed";

    // Safety-critical commands (step-up PIN)
    public const string SafetyStepUpRequired = "safety.step_up_required";
    public const string SafetyLocked = "safety.locked";
    public const string SafetyNotAllowed = "safety.not_allowed";
    public const string SafetyPinNotSet = "safety.pin_not_set";
    public const string SafetyPinIncorrect = "safety.pin_incorrect";
    public const string SafetyPasswordRequired = "safety.password_required";

    // Connectors and integrations
    public const string ConnectorsNotFound = "connectors.not_found";
    public const string IntegrationsInvalidConfig = "integrations.invalid_config";

    /// <summary>A setup/reauth flow that does not exist (any more): finished, cancelled, or expired after 15 min.</summary>
    public const string FlowsNotFound = "flows.not_found";

    // Device runtime: this process is a read-only standby (another instance on the same database runs the devices), or is
    // still deciding whether it runs them
    public const string RuntimeStandby = "runtime.standby";
    public const string RuntimeStarting = "runtime.starting";

    // Demo home: loaded only into an empty home (no floors, integrations or devices)
    public const string DemoNotEmpty = "demo.not_empty";

    // Backup export / import (imports only into an empty home)
    public const string BackupNotEmpty = "backup.not_empty";
    public const string BackupInvalid = "backup.invalid";
    public const string BackupUnsupportedVersion = "backup.unsupported_version";
    public const string BackupPassphraseRequired = "backup.passphrase_required";
    public const string BackupPassphraseIncorrect = "backup.passphrase_incorrect";

    // Automatic backups: a name that is not a kept backup; writing one failed (the data folder, the disk)
    public const string BackupNotFound = "backup.not_found";
    public const string BackupWriteFailed = "backup.write_failed";

    // History and energy
    public const string AttributesNotFound = "attributes.not_found";
    public const string HistoryInvalidRange = "history.invalid_range";
    public const string HistoryRangeTooLarge = "history.range_too_large";
    public const string HistoryInvalidResolution = "history.invalid_resolution";
    public const string EnergyTooManyRows = "energy.too_many_rows";

    // Scenes and automations
    public const string ScenesNotFound = "scenes.not_found";

    /// <summary>An automation uses the scene, so it cannot be deleted.</summary>
    public const string ScenesInUse = "scenes.in_use";
    public const string AutomationsNotFound = "automations.not_found";

    /// <summary>Somebody saved the scene or automation in the meantime.</summary>
    public const string AutomationsConcurrency = "automations.concurrency";
    public const string AutomationsAlreadyRunning = "automations.already_running";

    /// <summary>Field errors and problems of a definition.</summary>
    public const string AutomationsRequired = "automations.required";
    public const string AutomationsInvalidValue = "automations.invalid_value";
    public const string AutomationsInvalidTime = "automations.invalid_time";
    public const string AutomationsTooMany = "automations.too_many";

    /// <summary>The device, control, command or scene does not exist (any more).</summary>
    public const string AutomationsReferenceMissing = "automations.reference_missing";

    /// <summary>A sun trigger needs the home's latitude and longitude.</summary>
    public const string AutomationsLocationRequired = "automations.location_required";

    /// <summary>It holds a safety-critical command, but nobody allowed those.</summary>
    public const string AutomationsSafetyPermissionRequired = "automations.safety_permission_required";

    /// <summary>The value belongs to a person's device, which nobody sees: use the person instead.</summary>
    public const string AutomationsPersonDevice = "automations.person_device";

    /// <summary>The person does not share where they are.</summary>
    public const string AutomationsPersonNotShared = "automations.person_not_shared";

    /// <summary>A change of the mode never starts a safety-critical command.</summary>
    public const string AutomationsNotProven = "automations.not_proven";
    public const string AutomationsModeNotSafetyCritical = "automations.mode_not_safety_critical";

    /// <summary>With a safety-critical command, presence must name the person: anybody may join the household.</summary>
    public const string AutomationsPersonRequired = "automations.person_required";

    // People and notifications
    public const string PeopleNotFound = "people.not_found";

    /// <summary>Only the person themself switches tracking or sharing on, or says where they are.</summary>
    public const string PeopleOnlyThePerson = "people.only_the_person";
    public const string PeopleAccountInUse = "people.account_in_use";
    public const string PeopleDeviceNotUsable = "people.device_not_usable";
    public const string PeopleDeviceInUse = "people.device_in_use";

    /// <summary>A device that belongs to a person is not replaced: its history would show where they were.</summary>
    public const string PeopleDeviceNotReplaceable = "people.device_not_replaceable";
    public const string PeopleTooManyDevices = "people.too_many_devices";
    public const string NotificationsNotFound = "notifications.not_found";

    /// <summary>In runs: written by the engine.</summary>
    public const string AutomationsLoopDetected = AutomationCodes.LoopDetected;
    public const string AutomationsTooManyRuns = AutomationCodes.TooManyRuns;
    public const string AutomationsStepFailed = AutomationCodes.StepFailed;
}
