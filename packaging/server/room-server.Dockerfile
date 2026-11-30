# 合奏房间服务镜像。deploy-room-server.ps1 先在维护者电脑上把 src/RoomServer 发布为与平台无关的
# framework-dependent 输出（room-server/），服务器只拉运行时镜像、不装 SDK。chiseled 镜像默认以非 root 用户 app 运行。
ARG BASE_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
FROM ${BASE_IMAGE}
WORKDIR /app
COPY room-server/ ./
ENV DOTNET_EnableDiagnostics=0
EXPOSE 3132
ENTRYPOINT ["dotnet", "MabiTool.RoomServer.dll", "--host", "0.0.0.0", "--port", "3132"]
