using NFMWorldLibrary.Plugins;

[assembly: AiParameter("holdStart",
    Min = 0, Max = 200, Increment = 1, Default = 0,
    Description = "Ticks (21 Hz) after the start without steering.")]
[assembly: AiParameter("reverseStart",
    Min = 0, Max = 200, Increment = 1, Default = 0,
    Description = "Ticks spent reversing off the start.")]
[assembly: AiParameter("rubberBand",
    Min = 0, Max = 5, Increment = 0.1, Default = 0,
    Description = "Lifts the gas when leading; larger waits more.")]
[assembly: AiParameter("gasPauseMin",
    Min = 0, Max = 100, Increment = 1, Default = 0,
    Description = "Shortest gas pause between pushes, in ticks.")]
[assembly: AiParameter("aimLag",
    Min = 0, Max = 20, Increment = 1, Default = 0,
    Description = "Re-aims late when behind the player; 0 aims every tick.")]
[assembly: AiParameter("roadFollow",
    Min = 0, Max = 1, Increment = 0.05,
    Description = "Set to cut straight to gates and ramps unless leading; the value caps road following.")]
[assembly: AiParameter("steerTolerance",
    Min = 0, Max = 45, Increment = 1,
    Description = "Degrees off the aim left uncorrected.")]
[assembly: AiParameter("ramps",
    Values = ["auto", "avoid", "either", "take", "approach"],
    Description = "How ramps on the path are treated.")]
[assembly: AiParameter("turnStyle",
    Values = ["auto", "steer", "brake", "handbrake"],
    Description = "What it does in sharp turns.")]
[assembly: AiParameter("gasInTurns", Values = ["auto", "on", "off"], Description = "Keeps the gas down in sharp turns.")]
[assembly: AiParameter("landingSloppiness",
    Min = -1, Max = 1, Increment = 0.05, Default = 0,
    Description = "Added chance of not correcting a landing; -1 always corrects.")]
[assembly: AiParameter("landingMargin",
    Min = 0, Max = 10, Increment = 0.1, Default = 2,
    Description = "Stunt safety multiplier while behind the player.")]
[assembly: AiParameter("stunts",
    Values = ["auto", "none", "rolls", "backflips", "frontflips", "flips", "always"],
    Description = "Which stunts it performs.")]
[assembly: AiParameter("stuntCautionMax",
    Min = -1, Max = 1, Increment = 0.05,
    Description = "Upper bound on stunt caution; -1 is always eager.")]
[assembly: AiParameter("bounceLanding", Values = ["auto", "on", "off"], Description = "Drives as soon as wheels touch.")]
[assembly: AiParameter("perfectLanding", Values = ["auto", "on", "off"], Description = "Levels out completely before landing.")]
[assembly: AiParameter("repairAt",
    Min = 0, Max = 101, Increment = 1, Default = 50,
    Description = "Damage percentage at which it repairs on the way; over 100 disables.")]
[assembly: AiParameter("repairUrgentAt",
    Min = 0, Max = 101, Increment = 1, Default = 80,
    Description = "Damage percentage at which it detours to repair; over 100 disables.")]
[assembly: AiParameter("attack", Values = ["on", "off"], Description = "Whether it attacks the player.")]
[assembly: AiParameter("attackPower",
    Min = 0, Max = 100, Increment = 1, Default = 60,
    Description = "Power needed before attacking.")]
[assembly: AiParameter("attackRange",
    Min = 0, Max = 30000, Increment = 100, Default = 2000,
    Description = "Attack range per gate of gap, as a squared tenth distance.")]
[assembly: AiParameter("attackMinRange",
    Min = 0, Max = 30000, Increment = 100, Default = 0,
    Description = "Floor for the attack range.")]
[assembly: AiParameter("attackSight",
    Min = 0, Max = 180, Increment = 1, Default = 85,
    Description = "Degrees either side it notices the player.")]
[assembly: AiParameter("attackScale",
    Min = 0, Max = 10, Increment = 0.1, Default = 1,
    Description = "Multiplies the attack chance.")]
[assembly: AiParameter("attackMaxChance",
    Min = 0, Max = 1, Increment = 0.05, Default = 0.7,
    Description = "Cap on the attack chance.")]
[assembly: AiParameter("attackLeadMax",
    Min = 0, Max = 5, Increment = 0.1, Default = 1,
    Description = "How far ahead of the player it may aim.")]
[assembly: AiParameter("attackMaxTicks",
    Min = 0, Max = 1000, Increment = 10, Default = 500,
    Description = "Longest single attack.")]
[assembly: AiParameter("hunt",
    Values = ["off", "behind", "always"],
    Description = "Drives the route backwards to meet the player.")]
[assembly: AiParameter("huntGap",
    Min = 0, Max = 20, Increment = 1, Default = 3,
    Description = "Gate gap that starts a hunt with hunt=behind.")]
[assembly: AiParameter("huntMinPower", Min = 0, Max = 100, Increment = 1, Default = 50, Description = "Power needed to hunt.")]
[assembly: AiParameter("avoidPlayerLead",
    Min = 0, Max = 20, Increment = 1, Default = 0,
    Description = "Turns away from the player while this many gates ahead.")]
[assembly: AiParameter("camp", CampSpots = true, Description = "Waits at these camp spots until the player arrives.")]
