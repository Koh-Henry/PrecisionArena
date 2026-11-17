namespace PrecisionArena.Simulation;

public enum ShotStatus { Hit, Miss, Rejected }

public enum RejectReason { RoundNotActive, SequenceNotIncreasing, Retroactive, TickAlreadyUsed, OutOfBounds }

public enum AbortReason { Restart, FocusLoss, Menu, TimingDiscontinuity, QueueOverflow, Failure }

public enum RoundState { Running, Completed, Aborted }
