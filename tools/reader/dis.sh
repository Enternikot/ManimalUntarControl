#!/bin/bash
# reads the game's machine code: dis.sh "dis EFT.Player::Jump" "callers T::M" "calls T::M" "fields T"
# build once with: dotnet build dis.csproj -c Release -o bin
"$(dirname "$0")/bin/dis.exe" "$@" | cut -c1-230
