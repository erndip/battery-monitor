# Battery Monitor

A Windows batch script that displays a live battery status dashboard and logs data to a CSV file.

## Features

- Real-time battery metrics refreshed every second in a styled 50×30 console window
- ASCII art title header for a clean, readable display
- Data logged to CSV every 5 seconds for historical tracking

## Metrics Displayed

| Field | Description |
|---|---|
| Voltage (V) | Current battery voltage |
| ChargeRate (W) | Power draw while charging |
| DischargeRate (A) | Current draw while on battery |
| Charging | Whether the battery is actively charging |
| Discharging | Whether the battery is actively discharging |
| PowerOnline | Whether AC power is connected |
| RemainingCapacity | Remaining battery capacity |

## Usage

Double-click `battery-monitor.bat` or run it from a terminal:

```
battery-monitor.bat
```

Press `Ctrl+C` to stop.

## Log File

Battery data is appended to a CSV every 5 seconds:

```
%USERPROFILE%\OneDrive\Documents\BatteryMonitor\battery_status_dump.csv
```

The directory is created automatically on first run. Each row includes a timestamp alongside all battery metrics, making the log suitable for charting or analysis in Excel or any CSV-compatible tool.

## Requirements

- Windows (uses WMI via PowerShell)
- A laptop or device with a battery recognized by Windows
