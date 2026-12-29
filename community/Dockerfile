FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /build
COPY global.json .
COPY src src
RUN dotnet publish src/KanbanTasker.Api -c Release -o /out -p:UseAppHost=false
RUN chmod -R a+rX /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ .
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /app/wwwroot /state/keys /state/files && chown -R app:app /state
COPY LICENSE.txt THIRD_PARTY_NOTICES.md THIRD_PARTY_LICENSES.txt /usr/share/doc/kanban-tasker/
RUN chmod 0755 /usr/share/doc/kanban-tasker && chmod 0644 /usr/share/doc/kanban-tasker/*
USER app
RUN --network=none test -r KanbanTasker.Api.dll && test -r /usr/share/doc/kanban-tasker/LICENSE.txt
EXPOSE 8080
ENTRYPOINT ["dotnet","KanbanTasker.Api.dll"]
