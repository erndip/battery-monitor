@echo off
title Styled Battery Monitor

:: Set window size to the new precise dimensions
mode con: cols=50 lines=30

:: This is the main loop that will run continuously.
:loop

:: We execute a single PowerShell command that does everything to prevent flickering:
:: 1. Clears the host (the screen).
:: 2. Writes the new, centered ASCII art title.
:: 3. Writes a header with a current timestamp.
:: 4. Gets and displays the detailed, human-readable battery data.
:: 5. Writes a footer border.
powershell "Clear-Host; Write-Host '  BBBBB   AAA  TTTTT TTTTT EEEEE RRRR  YY  YY'; Write-Host '  B   B  A   A   T     T   E     R   R  Y  Y '; Write-Host '  BBBBB  AAAAA   T     T   EEEE  RRRR    YY   '; Write-Host '  B   B  A   A   T     T   E     R R      Y   '; Write-Host '  BBBBB  A   A   T     T   EEEEE R  RR    Y   '; Write-Host ''; Write-Host '  M   M  OOO  N   N IIIII TTTTT  OOO  RRRR '; Write-Host '  MM MM O   O NN  N   I     T   O   O R   R'; Write-Host '  M M M O   O N N N   I     T   O   O RRRR '; Write-Host '  M   M O   O N  NN   I     T   O   O R R  '; Write-Host '  M   M  OOO  N   N IIIII   T    OOO  R  RR'; Write-Host ''; Write-Host '=================================================='; Write-Host 'Data at '$(Get-Date); Write-Host; Get-WmiObject -Class BatteryStatus -Namespace root\wmi | Select-Object @{Name='Voltage (V)'; Expression={$_.Voltage / 1000}}, @{Name='ChargeRate (W)'; Expression={$_.ChargeRate / 1000}}, @{Name='DischargeRate (A)'; Expression={$_.DischargeRate / 1000}}, Charging, Discharging, PowerOnline, RemainingCapacity | Format-List; Write-Host '=================================================='"

:: Waits for 1 second before the next update.
:: The "> nul" part hides the timeout countdown message.
timeout /t 1 /nobreak > nul

:: Jumps back to the beginning of the loop.
goto loop

