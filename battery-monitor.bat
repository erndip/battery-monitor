@echo off
title Styled Battery Monitor & Data Logger

:: Set window size to the new precise dimensions
mode con: cols=50 lines=30

:: Create the directory for the log file if it doesn't exist
if not exist "C:\Users\ernie\OneDrive\Documents\BatteryMonitor\" mkdir "C:\Users\ernie\OneDrive\Documents\BatteryMonitor\"

:: Initialize a counter for the one-minute data dump
set /a "counter=0"

:: This is the main loop that will run continuously.
:loop

:: We execute a single PowerShell command that does everything to prevent flickering:
:: 1. Clears the host (the screen).
:: 2. Writes the new, centered ASCII art title.
:: 3. Writes a header with a current timestamp.
:: 4. Gets and displays the detailed, human-readable battery data.
:: 5. Writes a footer border.
powershell "Clear-Host; Write-Host '  BBBBB   AAA  TTTTT TTTTT EEEEE RRRR  YY  YY'; Write-Host '  B   B  A   A   T     T   E     R   R  Y  Y '; Write-Host '  BBBBB  AAAAA   T     T   EEEE  RRRR    YY   '; Write-Host '  B   B  A   A   T     T   E     R R      Y   '; Write-Host '  BBBBB  A   A   T     T   EEEEE R  RR    Y   '; Write-Host ''; Write-Host '  M   M  OOO  N   N IIIII TTTTT  OOO  RRRR '; Write-Host '  MM MM O   O NN  N   I     T   O   O R   R'; Write-Host '  M M M O   O N N N   I     T   O   O RRRR '; Write-Host '  M   M O   O N  NN   I     T   O   O R R  '; Write-Host '  M   M  OOO  N   N IIIII   T    OOO  R  RR'; Write-Host ''; Write-Host '=================================================='; Write-Host 'Data at '$(Get-Date); Write-Host; Get-WmiObject -Class BatteryStatus -Namespace root\wmi | Select-Object @{Name='Voltage (V)'; Expression={$_.Voltage / 1000}}, @{Name='ChargeRate (W)'; Expression={$_.ChargeRate / 1000}}, @{Name='DischargeRate (A)'; Expression={$_.DischargeRate / 1000}}, Charging, Discharging, PowerOnline, RemainingCapacity | Format-List; Write-Host '=================================================='"

:: Increment the counter each second
set /a "counter+=1"

:: Check if 60 seconds have passed. GEQ (Greater or Equal) is used for safety.
if %counter% GEQ 60 (
    :: Reset the counter
    set /a "counter=0"
    
    :: Silently run a second PowerShell command to append the data to a CSV file.
    :: -NoTypeInformation prevents PowerShell from adding a header on each append.
    powershell -Command "Get-WmiObject -Class BatteryStatus -Namespace root\wmi | Select-Object @{Name='Timestamp'; Expression={(Get-Date).ToString('yyyy-MM-dd HH:mm:ss')}}, @{Name='Voltage(V)'; Expression={$_.Voltage / 1000}}, @{Name='ChargeRate(W)'; Expression={$_.ChargeRate / 1000}}, @{Name='DischargeRate(A)'; Expression={$_.DischargeRate / 1000}}, Charging, Discharging, PowerOnline, RemainingCapacity | Export-Csv -Path 'C:\Users\ernie\OneDrive\Documents\BatteryMonitor\battery_status_dump.csv' -Append -NoTypeInformation"

    :: Add a confirmation message to the screen. This will be visible for 1 second.
    echo Data dumped at %TIME% to C:\Users\ernie\OneDrive\Documents\BatteryMonitor\battery_status_dump.csv
)

:: Waits for 1 second before the next update.
timeout /t 1 /nobreak > nul

:: Jumps back to the beginning of the loop.
goto loop


