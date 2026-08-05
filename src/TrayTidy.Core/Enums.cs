namespace TrayTidy.Core;

public enum AppCategory { General, Task, Communication, Resident, Unknown }
public enum AppCleanupPolicy { AlwaysKeep, Ask, DefaultClose }
public enum RecommendationLevel { Protected, Recommended, Optional, NotRecommended, InsufficientData }
public enum RecommendationConfidence { High, Medium, Low }
public enum AnomalyType { UnresponsiveWindow, SuspectedResidualHelper, DuplicateIdleInstance, CurrentBackgroundHighUsage }
public enum TerminationMode { Graceful, ForceTree }
public enum TerminationResultCode { Success, AlreadyExited, StillRunning, NeedsUserInteraction, StateChanged, Protected, AccessDenied, IdentityMismatch, Failed }
public enum UserDecision { Close, Keep, Ignore }
public enum CleanupAction { Graceful, ForceTree }
public enum ScanPhase { Starting, SnapshotComplete, Sampling, Complete, Cancelled, Failed }
public enum AiAdviceKind { KeepRunning, CloseIfUnused, Unknown }
public enum AiAdvisorFailureKind { None, Disabled, InvalidConfiguration, Authentication, Timeout, HttpError, InvalidResponse, ResponseTooLarge }
public enum AiConnectionTestResult { Success, InvalidConfiguration, AuthenticationFailed, Timeout, ProtocolIncompatible, Failed }
