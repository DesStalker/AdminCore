FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21
ARG REVISION
LABEL org.opencontainers.image.title="AdminCore Server" org.opencontainers.image.version="2.1.1" org.opencontainers.image.revision=$REVISION
WORKDIR /opt/admincore/server
COPY publish/ ./
COPY --chmod=0555 server-entry.sh /usr/local/bin/admincore
COPY --chmod=0555 server-health.sh /usr/local/bin/admincore-health
RUN install -d -o app -g app -m 0700 /srv/admincore/shared
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    HOME=/srv/admincore/shared \
    AdminCore__ModuleRoot=/srv/admincore/shared/modules \
    AdminCore__DesktopDistribution=/opt/admincore/desktop-download
EXPOSE 8080
ENTRYPOINT ["/usr/local/bin/admincore"]
