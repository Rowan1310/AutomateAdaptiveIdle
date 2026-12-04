
# Automate Adaptive Idle

A companion SMAPI mod for Automate.

## Features

- Detects when all Automate machines are Processing or Disabled.
- Extends the Automate countdown during idle periods.
- Returns to normal Automate timing when machines are potentially ready.
- Uses Harmony and reflection.
- Does not modify the original Automate DLL.
- Fails safely to normal Automate behavior if detection fails.

## Configuration

`config.json`

- Enabled: true
- IdleIntervalTicks: 120

IdleIntervalTicks is clamped between 60 and 600.

## Installation

1. Build the project.
2. Copy the generated folder into Mods.
3. Keep Automate installed.
4. Launch Stardew Valley and check SMAPI log.
