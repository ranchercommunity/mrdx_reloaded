# Set Working Directory
Split-Path $MyInvocation.MyCommand.Path | Push-Location
[Environment]::CurrentDirectory = $PWD

Remove-Item "$env:RELOADEDIIMODS/ChooseCombination/*" -Force -Recurse
dotnet publish "./ChooseCombination.csproj" -c Release -o "$env:RELOADEDIIMODS/ChooseCombination" /p:OutputPath="./bin/Release" /p:ReloadedILLink="true"

# Restore Working Directory
Pop-Location