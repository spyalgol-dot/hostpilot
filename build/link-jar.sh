#!/bin/bash
# Builds the HostPilot Link mod on Linux. link/gradle.properties tells Java to trust what Windows trusts, and there is
# no such list here. What stands in Gradle's own home wins over that file, so this gives it one of its own.
set -euo pipefail
cd "$(dirname "$0")/../link"
export GRADLE_USER_HOME=$PWD/.gradle/linux-home
mkdir -p "$GRADLE_USER_HOME"
printf '%s\n' 'org.gradle.jvmargs=-Xmx1G' 'systemProp.javax.net.ssl.trustStoreType=jks' > "$GRADLE_USER_HOME/gradle.properties"
./gradlew jar --no-daemon
