ARG DOTNET=7.0
ARG VARIANT=bullseye
FROM mcr.microsoft.com/devcontainers/dotnet:${DOTNET}-${VARIANT}

# System tools and dependencies.
RUN true \
    && apt update \
    && export DEBIAN_FRONTEND=noninteractive \
    && apt -y install --no-install-recommends \
    git-lfs \
    nuget \
    apt-transport-https \
    dirmngr \
    gnupg \
    ca-certificates \
    && nuget update -self \
    && (  apt-key adv --keyserver hkp://keyserver.ubuntu.com:80 --recv-keys 3FA7E0328081BFF6A14DA29AA6A19B38D3D831EF ) \
    && ( echo "deb https://download.mono-project.com/repo/debian stable-buster main" > /etc/apt/sources.list.d/mono-official-stable.list ) \
    && apt update \
    && apt -y install --no-install-recommends \
    mono-devel \
    msbuild \
    && rm -rf /var/lib/apt/lists/* \
    && ( curl -o- https://raw.githubusercontent.com/nvm-sh/nvm/v0.39.3/install.sh | bash ) \
    && export NVM_DIR="/usr/local/share/nvm" \
    && [ -s "$NVM_DIR/nvm.sh" ] && \. "$NVM_DIR/nvm.sh" \
    && nvm install 18 \
    ;

# Quality of life tooling
RUN true \
    && echo "alias ls='ls --color=auto'" >> /root/.bashrc \
    && echo "alias ll='ls -alF'" >> /root/.bashrc \
    && echo "alias ls='ls --color=auto'" >> /root/.zshrc \
    && echo "alias ll='ls -alF'" >> /root/.zshrc \
    && echo 'PS1="${debian_chroot:+($debian_chroot)}\[\033[01;32m\]\u@\h\[\033[00m\]:\[\033[01;34m\]\w\[\033[00m\]\$ "' >> /root/.bashrc \
    && echo 'PS1="\[\e]0;${debian_chroot:+($debian_chroot)}\u@\h: \w\a\]$PS1"' >> /root/.bashrc \
    && echo 'touch $HISTFILE' >> /root/.bashrc \
    ;

