#!/usr/bin/env bash
# 服务器一次性加固。以 deploy 账户经 sudo 运行，可重复执行：
#   1. SSH 只接受密钥登录，禁止 root 与密码登录（先 sshd -t 校验再重载，已建立的会话不受影响）。
#   2. 安全补丁自动安装、fail2ban 保护 SSH。
#   3. Docker 日志单文件 10 MiB、保留 3 个；未配置镜像加速时使用腾讯云内网的 Docker Hub 镜像。
#   4. 没有交换空间时建 2 GiB 交换文件，swappiness 10。
# 入站端口由云控制台防火墙控制（Docker 发布的端口绕过 ufw），本脚本不改 ufw。
set -euo pipefail
if [[ $EUID -ne 0 ]]; then echo "请用 sudo 运行" >&2; exit 1; fi
if [[ ! -s /home/deploy/.ssh/authorized_keys ]]; then echo "deploy 账户还没有登记公钥，停止以免锁死 SSH" >&2; exit 1; fi

cat > /etc/ssh/sshd_config.d/00-moongate.conf <<'EOF'
PubkeyAuthentication yes
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitRootLogin no
EOF
chmod 644 /etc/ssh/sshd_config.d/00-moongate.conf
sshd -t
systemctl reload-or-restart ssh
echo "SSH：已只允许密钥登录"

export DEBIAN_FRONTEND=noninteractive
apt-get update -q
apt-get install -y -q unattended-upgrades fail2ban
cat > /etc/apt/apt.conf.d/20auto-upgrades <<'EOF'
APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";
EOF
systemctl enable --now fail2ban
echo "安全补丁自动安装与 fail2ban：已启用"

before=$(cat /etc/docker/daemon.json 2>/dev/null || true)
python3 - <<'EOF'
import json, pathlib
path = pathlib.Path("/etc/docker/daemon.json")
text = path.read_text() if path.exists() else ""
config = json.loads(text) if text.strip() else {}
config["log-driver"] = "json-file"
config.setdefault("log-opts", {}).update({"max-size": "10m", "max-file": "3"})
config.setdefault("registry-mirrors", ["https://mirror.ccs.tencentyun.com"])
path.parent.mkdir(parents=True, exist_ok=True)
path.write_text(json.dumps(config, indent=2) + "\n")
EOF
if [[ "$before" != "$(cat /etc/docker/daemon.json)" ]]; then
  systemctl restart docker
  echo "Docker：日志上限与镜像加速已写入并重启"
else
  echo "Docker：配置无变化"
fi

if ! swapon --noheadings --show | grep -q .; then
  fallocate -l 2G /swapfile
  chmod 600 /swapfile
  mkswap /swapfile >/dev/null
  swapon /swapfile
  grep -q '^/swapfile ' /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab
  echo "交换文件：已建 2 GiB"
fi
echo 'vm.swappiness=10' > /etc/sysctl.d/90-moongate.conf
sysctl -q --system
echo "完成"
