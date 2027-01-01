FROM mcr.microsoft.com/dotnet/sdk:10.0-noble

ENV DEBIAN_FRONTEND=noninteractive \
    ANDROID_HOME=/opt/android-sdk \
    ANDROID_SDK_ROOT=/opt/android-sdk \
    JAVA_HOME=/opt/java-25 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

ENV PATH=/opt/android-sdk/cmdline-tools/latest/bin:/opt/android-sdk/platform-tools:$PATH

# Install the native Linux toolchain and the JDK used by the Android Gradle build.
RUN apt-get -o Acquire::Retries=5 update \
    && apt-get -o Acquire::Retries=5 install -y --no-install-recommends \
        ca-certificates \
        curl \
        unzip \
        zip \
        git \
        python3 \
        build-essential \
        clang \
        cmake \
        ninja-build \
        pkg-config \
        libpam0g-dev \
        libssl-dev \
    && rm -rf /var/lib/apt/lists/*

# Gradle toolchain is pinned to Java 25 by the Android build. Install
# an actual JDK 25 in the image so Foojay auto-provisioning is not required
# (and cannot fail due to an unavailable Linux x86_64 download mapping).
RUN set -eux; \
    mkdir -p /opt/java-25; \
    curl --fail --location --retry 5 --retry-all-errors \
        https://api.adoptium.net/v3/binary/latest/25/ga/linux/x64/jdk/hotspot/normal/eclipse \
        -o /tmp/temurin-25.tar.gz; \
    tar -xzf /tmp/temurin-25.tar.gz -C /opt/java-25 --strip-components=1; \
    rm -f /tmp/temurin-25.tar.gz; \
    test -x "${JAVA_HOME}/bin/java"; \
    "${JAVA_HOME}/bin/java" -version
# Tether's app/build.gradle.kts declares release(37) with minorApiLevel = 1.
# Android SDK platform package IDs use the dotted minor version (android-37.1),
# not the invalid "android-37-ext1" spelling.
RUN set -eux; \
    mkdir -p "${ANDROID_HOME}/cmdline-tools" /tmp/android-tools; \
    curl --fail --location --retry 5 --retry-all-errors \
        https://dl.google.com/android/repository/commandlinetools-linux-13114758_latest.zip \
        -o /tmp/android-tools.zip; \
    unzip -q /tmp/android-tools.zip -d /tmp/android-tools; \
    mv /tmp/android-tools/cmdline-tools "${ANDROID_HOME}/cmdline-tools/latest"; \
    rm -rf /tmp/android-tools /tmp/android-tools.zip; \
    yes | sdkmanager --sdk_root="${ANDROID_HOME}" --licenses >/dev/null; \
    sdkmanager --sdk_root="${ANDROID_HOME}" \
        "platform-tools" \
        "platforms;android-37.1" \
        "build-tools;37.0.0"; \
    test -f "${ANDROID_HOME}/platforms/android-37.1/android.jar"; \
    test -x "${ANDROID_HOME}/build-tools/37.0.0/aapt2"; \
    rm -rf "${ANDROID_HOME}/.temp"

WORKDIR /src
COPY . /src

# Compile native/PAM code while the image is still privileged. These checks
# exercise the PAM build itself, not a simulated desktop login session.
RUN make -C services/pam-tether clean \
    && make -C services/pam-tether test \
    && make -C services/pam-tether pam_tether.so

# Compile daemon and CLI before switching to an unprivileged test identity.
RUN dotnet restore tests/Tether.LinuxTests/Tether.LinuxTests.csproj \
    && dotnet build services/communication-service/Tether.LinuxDaemon/Tether.LinuxDaemon.csproj \
        --configuration Release --no-restore \
    && dotnet build tests/Tether.LinuxTests/Tether.LinuxTests.csproj \
        --configuration Release --no-restore \
    && dotnet build tools/tetherctl/Tether.Cli.csproj --configuration Release \
    && chmod +x /src/apps/android-companion/gradlew

# The daemon deliberately refuses to launch desktop tools as root when there is
# no real logind graphical session. Docker build containers are headless and
# have no logind seat, so running integration-style unit tests as root tests
# the production safety refusal instead of the behavior under test. Run the
# suite as an ordinary user; production root/session enforcement remains intact.
RUN useradd --create-home --uid 10001 --shell /bin/bash tether-ci \
    && chown -R tether-ci:tether-ci /src "${ANDROID_HOME}" \
    && chmod -R u+rwX,go+rX "${ANDROID_HOME}"

USER tether-ci
ENV HOME=/home/tether-ci \
    DOTNET_CLI_HOME=/home/tether-ci/.dotnet \
    GRADLE_USER_HOME=/home/tether-ci/.gradle \
    ANDROID_USER_HOME=/home/tether-ci/.android

# Run the full Linux regression suite without requiring a graphical login.
RUN dotnet test tests/Tether.LinuxTests/Tether.LinuxTests.csproj \
        --configuration Release --no-restore --no-build \
        --logger "console;verbosity=minimal"

# Build both distribution flavors and run their JVM unit tests. Debug variants
# deliberately do not require release-signing credentials.
RUN cd /src/apps/android-companion \
    && test -f ./gradlew \
    && sed -i 's/\r$//' ./gradlew \
    && chmod +x ./gradlew \
    && /bin/sh ./gradlew --no-daemon \
        :app:assembleNormalDebug \
        :app:assembleBypassDebug \
        :app:testNormalDebugUnitTest \
        :app:testBypassDebugUnitTest
