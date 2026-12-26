FROM mcr.microsoft.com/dotnet/sdk:10.0-noble
ENV DEBIAN_FRONTEND=noninteractive ANDROID_HOME=/opt/android-sdk ANDROID_SDK_ROOT=/opt/android-sdk JAVA_HOME=/usr/lib/jvm/java-21-openjdk-amd64 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
ENV PATH=/opt/android-sdk/cmdline-tools/latest/bin:/opt/android-sdk/platform-tools:$PATH
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl unzip zip git python3 build-essential clang cmake ninja-build pkg-config libpam0g-dev libssl-dev openjdk-21-jdk-headless && rm -rf /var/lib/apt/lists/*
RUN mkdir -p "$ANDROID_HOME/cmdline-tools" /tmp/android-tools && curl --fail --location --retry 5 --retry-all-errors https://dl.google.com/android/repository/commandlinetools-linux-13114758_latest.zip -o /tmp/android-tools.zip && unzip -q /tmp/android-tools.zip -d /tmp/android-tools && mv /tmp/android-tools/cmdline-tools "$ANDROID_HOME/cmdline-tools/latest" && rm -rf /tmp/android-tools /tmp/android-tools.zip && yes | sdkmanager --sdk_root="$ANDROID_HOME" --licenses >/dev/null && sdkmanager --sdk_root="$ANDROID_HOME" "platform-tools" "platforms;android-37" "platforms;android-37-ext1" "build-tools;37.0.0" && rm -rf "$ANDROID_HOME/.temp"
WORKDIR /src
COPY . /src
RUN make -C services/pam-tether clean && make -C services/pam-tether test && make -C services/pam-tether pam_tether.so
RUN dotnet restore tests/Tether.LinuxTests/Tether.LinuxTests.csproj && dotnet build services/communication-service/Tether.LinuxDaemon/Tether.LinuxDaemon.csproj --configuration Release --no-restore && dotnet build tools/tetherctl/Tether.Cli.csproj --configuration Release && dotnet test tests/Tether.LinuxTests/Tether.LinuxTests.csproj --configuration Release --no-restore --logger "console;verbosity=minimal"
RUN cd /src/apps/android-companion && chmod +x ./gradlew && ./gradlew --no-daemon :app:assembleNormalDebug :app:assembleBypassDebug :app:testNormalDebugUnitTest :app:testBypassDebugUnitTest
