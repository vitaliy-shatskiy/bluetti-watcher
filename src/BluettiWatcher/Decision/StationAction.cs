namespace BluettiWatcher.Decision;

/// <summary>
/// What the service does after a decision. EcoOn, EmergencyOn, MainsBack and Hibernate run a command whose success is
/// confirmed with <see cref="StationDecision.Complete"/>; Stop and HibernateWarning are events (the flag hears them
/// through the battery write); HibernateDelayed is an event: hibernate held back by the rebase rule, once per rebase;
/// ModeDropped is an event: an observed mains change dropped a page choice whose command had not run.
/// </summary>
internal enum StationAction { EcoOn, EmergencyOn, Stop, HibernateWarning, Hibernate, MainsBack, HibernateDelayed, ModeDropped }
