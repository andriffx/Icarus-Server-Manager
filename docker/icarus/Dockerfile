FROM debian:13-slim AS steamcmd

RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl \
    && mkdir /steamcmd \
    && curl --fail --silent --show-error --location --retry 3 \
        https://media.steampowered.com/installer/steamcmd_linux.tar.gz -o /tmp/steamcmd.tar.gz \
    && tar -xzf /tmp/steamcmd.tar.gz -C /steamcmd

FROM debian:13-slim

RUN apt-get update && apt-get install -y --no-install-recommends \
        ca-certificates gosu lib32gcc-s1 wine wine64 xvfb \
    && rm -rf /var/lib/apt/lists/* \
    && install -d -m 1777 /tmp/.X11-unix

ARG ICARUS_UID=1000
ARG ICARUS_GID=1000
RUN test "$ICARUS_GID" -gt 0 \
    && groupadd --non-unique --gid "$ICARUS_GID" icarus \
    && useradd --create-home --uid "$ICARUS_UID" --gid icarus icarus

ENV HOME=/home/icarus \
    WINEPREFIX=/home/icarus/wine \
    WINEDLLOVERRIDES="mscoree,mshtml=" \
    WINEDEBUG=fixme-all \
    LANG=C.UTF-8 \
    DISPLAY=:99

WORKDIR /home/icarus
COPY --from=steamcmd /steamcmd /opt/steamcmd
COPY --chmod=755 entrypoint.sh /usr/local/bin/icarus-server
ENTRYPOINT ["icarus-server"]
