#!/usr/bin/env bash
set -e

# Global dotnet tools (liquid, dotnet-ef, ...) install into ~/.dotnet/tools, which is
# not on PATH by default. LiquidTestReports.Cli targets net8.0/net9.0 while machines
# running this repo may only carry the .NET 10 runtime, so allow roll-forward.
export PATH="$HOME/.dotnet/tools:$PATH"
export DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-LatestMajor}"

# Define paths
BUILD_SOLUTION="Task/Runner/Nuke.sln"
BUILD_OUTPUT="Task/Runner/Nuke/bin/Debug/Nuke.dll"
BUILD_EXECUTABLE="Task/Runner/Nuke/bin/Debug/Nuke"

# Function to check if build is up to date
is_build_current() {
    # Check if output exists
    if [[ ! -f "$BUILD_OUTPUT" ]] && [[ ! -f "$BUILD_EXECUTABLE" ]]; then
        return 1
    fi
    
    # Check if any source files are newer than the output
    local output_file="$BUILD_OUTPUT"
    if [[ -f "$BUILD_EXECUTABLE" ]]; then
        output_file="$BUILD_EXECUTABLE"
    fi
    
    # Check solution file and project files
    if [[ "$BUILD_SOLUTION" -nt "$output_file" ]]; then
        return 1
    fi
    
    # Check individual project files
    if find Task/Runner -name "*.csproj" -newer "$output_file" | grep -q .; then
        return 1
    fi
    
    # Check Build.cs and other source files
    if find Task/Runner/Nuke -name "*.cs" -newer "$output_file" | grep -q .; then
        return 1
    fi
    
    return 0
}

# Build if necessary
if ! is_build_current; then
    echo "Building Nuke solution..."
    dotnet build "$BUILD_SOLUTION" --verbosity quiet
fi

# Run the built executable
if [[ -f "$BUILD_EXECUTABLE" ]]; then
    exec "$BUILD_EXECUTABLE" "$@"
elif [[ -f "$BUILD_OUTPUT" ]]; then
    exec dotnet "$BUILD_OUTPUT" "$@"
else
    echo "Error: Could not find built Nuke executable"
    exit 1
fi