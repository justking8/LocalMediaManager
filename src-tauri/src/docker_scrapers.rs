// Extracted from lib.rs: Local Docker scrapers (Amane/MetaTube) & desktop log snapshot helpers.
use super::*;
#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct LocalDockerScrapersStatus {
    docker_installed: bool,
    docker_running: bool,
    docker_version: String,
    docker_desktop_installed: bool,
    docker_compose_available: bool,
    docker_compose_version: String,
    environment_state: String,
    environment_reason: String,
    environment_hint: String,
    stack_dir: String,
    compose_exists: bool,
    amane_port: u16,
    amane_exists: bool,
    amane_running: bool,
    amane_status: String,
    amane_url: String,
    amane_token_ready: bool,
    amane_token: String,
    meta_tube_port: u16,
    meta_tube_exists: bool,
    meta_tube_running: bool,
    meta_tube_status: String,
    meta_tube_url: String,
    amane_image_exists: bool,
    meta_tube_image_exists: bool,
    missing_images: Vec<String>,
    configured_proxy: String,
    switched_ports: Vec<SwitchedPort>,
    message: String,
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct DesktopLogSnapshot {
    desktop_log: String,
    docker_scrapers_report: String,
    runtime_mode: String,
}

#[derive(Clone, Debug, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub(crate) struct SwitchedPort {
    pub(crate) service: String,
    pub(crate) old_port: u16,
    pub(crate) new_port: u16,
    pub(crate) reason: String,
}

pub(crate) const DEFAULT_AMANE_PORT: u16 = 18086;
pub(crate) const DEFAULT_METATUBE_PORT: u16 = 8080;
pub(crate) const LMM_RESERVED_PORTS: [u16; 3] = [47831, 8088, 47931];

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct ScraperPortCheckResult {
    amane: PortCheck,
    meta_tube: PortCheck,
    all_valid: bool,
}

#[derive(Clone, Debug, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub(crate) struct PortCheck {
    pub(crate) port: u16,
    pub(crate) status: String,
    pub(crate) message: String,
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct LocalDockerScraperLogs {
    service: String,
    lines: Vec<String>,
    message: String,
}

pub(crate) fn validate_local_scraper_ports(
    amane_port: Option<u16>,
    meta_tube_port: Option<u16>,
) -> Result<(u16, u16), String> {
    let amane = amane_port.unwrap_or(DEFAULT_AMANE_PORT);
    let metatube = meta_tube_port.unwrap_or(DEFAULT_METATUBE_PORT);
    for (label, port) in [
        ("Amane", amane),
        ("MetaTube", metatube),
    ] {
        if port < 1024 {
            return Err(format!(
                "{label} 端口无效（{port}），请填写 1024～65535 之间的端口。"
            ));
        }
    }
    if amane == metatube {
        return Err("Amane 与 MetaTube 端口不能相同。".into());
    }
    Ok((amane, metatube))
}

pub(crate) fn parse_excluded_port_ranges(output: &str) -> Vec<(u16, u16)> {
    let mut ranges = Vec::new();
    for line in output.lines() {
        let parts: Vec<&str> = line.split_whitespace().collect();
        if parts.len() < 2 {
            continue;
        }
        let Ok(start) = parts[0].parse::<u16>() else {
            continue;
        };
        let Ok(end) = parts[1].parse::<u16>() else {
            continue;
        };
        if start <= end && start >= 1024 {
            ranges.push((start, end));
        }
    }
    ranges.sort_unstable();
    ranges.dedup();
    ranges
}

pub(crate) fn port_in_excluded_range(port: u16, ranges: &[(u16, u16)]) -> bool {
    ranges.iter().any(|(start, end)| port >= *start && port <= *end)
}

pub(crate) fn lmm_reserved_ports() -> HashSet<u16> {
    let mut reserved: HashSet<u16> = LMM_RESERVED_PORTS.into_iter().collect();
    for key in ["LMM_BRIDGE_URL", "LMM_PUBLIC_SERVER_ORIGIN"] {
        if let Ok(raw) = std::env::var(key) {
            if let Ok(uri) = raw.parse::<tauri::Url>() {
                if let Some(port) = uri.port() {
                    reserved.insert(port);
                }
            }
        }
    }
    reserved
}

#[cfg(windows)]
pub(crate) fn managed_container_ports() -> HashSet<u16> {
    let mut ports = HashSet::new();
    for name in ["lmm-amane", "lmm-metatube"] {
        let Ok(out) = run_docker_command_short(None, &["port", name]) else {
            continue;
        };
        if !out.status.success() {
            continue;
        }
        for line in String::from_utf8_lossy(&out.stdout).lines() {
            if let Some((_, port)) = line.trim().rsplit_once(':') {
                if let Ok(port) = port.parse::<u16>() {
                    ports.insert(port);
                }
            }
        }
    }
    ports
}

#[cfg(windows)]
pub(crate) fn windows_excluded_port_ranges() -> Vec<(u16, u16)> {
    let mut ranges = Vec::new();
    for family in ["ipv4", "ipv6"] {
        let mut command = Command::new("netsh");
        command
            .args([
                "int",
                family,
                "show",
                "excludedportrange",
                "protocol=tcp",
            ])
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .creation_flags(0x0800_0000);
        if let Ok(output) = run_process_with_timeout(command, Duration::from_secs(5)) {
            if output.status.success() {
                ranges.extend(parse_excluded_port_ranges(&String::from_utf8_lossy(
                    &output.stdout,
                )));
            }
        }
    }
    ranges.sort_unstable();
    ranges.dedup();
    ranges
}

pub(crate) fn tcp_port_is_bindable(port: u16) -> bool {
    TcpListener::bind(("127.0.0.1", port)).is_ok()
}

pub(crate) fn evaluate_single_port(
    port: u16,
    reserved: &HashSet<u16>,
    excluded: &[(u16, u16)],
    managed: &HashSet<u16>,
    bindable: bool,
) -> PortCheck {
    let status = |status: &str, message: String| PortCheck {
        port,
        status: status.to_string(),
        message,
    };
    if !(1024..=65535).contains(&port) {
        return status("invalid", "端口必须在 1024～65535 之间。".into());
    }
    if reserved.contains(&port) {
        return status(
            "lmm_reserved",
            format!("端口 {port} 是软件自身保留端口（Bridge/Web/Edge），不能用于刮削服务。"),
        );
    }
    if port_in_excluded_range(port, excluded) {
        return status(
            "reserved",
            format!("端口 {port} 位于 Windows/Hyper-V/WSL2 系统保留段，无法绑定。"),
        );
    }
    if bindable {
        return status("free", format!("端口 {port} 可用。"));
    }
    if managed.contains(&port) {
        return status(
            "free",
            format!("端口 {port} 当前由本软件托管容器占用，可复用于重建/启动。"),
        );
    }
    status(
        "occupied",
        format!("端口 {port} 已被其他程序占用，请更换端口。"),
    )
}

pub(crate) fn evaluate_pair_port(
    port: u16,
    all: [u16; 2],
    reserved: &HashSet<u16>,
    excluded: &[(u16, u16)],
    managed: &HashSet<u16>,
) -> PortCheck {
    if all.iter().filter(|candidate| **candidate == port).count() > 1 {
        return PortCheck {
            port,
            status: "duplicate".into(),
            message: format!("端口 {port} 在刮削服务中重复，请为每个服务分配不同端口。"),
        };
    }
    evaluate_single_port(port, reserved, excluded, managed, tcp_port_is_bindable(port))
}

#[cfg(windows)]
pub(crate) fn inspect_scraper_ports(ports: [u16; 2]) -> Result<ScraperPortCheckResult, String> {
    let reserved = lmm_reserved_ports();
    let excluded = windows_excluded_port_ranges();
    let managed = managed_container_ports();
    let amane = evaluate_pair_port(ports[0], ports, &reserved, &excluded, &managed);
    let meta_tube = evaluate_pair_port(ports[1], ports, &reserved, &excluded, &managed);
    let all_valid = [&amane, &meta_tube]
        .iter()
        .all(|check| check.status == "free");
    Ok(ScraperPortCheckResult {
        amane,
        meta_tube,
        all_valid,
    })
}

pub(crate) fn choose_ports_with<F>(
    initial: [u16; 2],
    mut check: F,
) -> ([u16; 2], Vec<SwitchedPort>)
where
    F: FnMut(u16) -> PortCheck,
{
    let preferred: [&[u16]; 2] = [
        &[18086, 18186, 28086, 38086],
        &[8080, 18088, 28088, 38088],
    ];
    let services = ["amane", "metatube"];
    let mut selected = [0_u16; 2];
    let mut used = HashSet::new();
    let mut switched = Vec::new();
    for index in 0..2 {
        let original = initial[index];
        let first = check(original);
        let can_keep = first.status == "free" && !used.contains(&original);
        if can_keep {
            selected[index] = original;
            used.insert(original);
            continue;
        }
        let reason = if used.contains(&original) {
            format!("端口 {original} 与其他刮削服务重复。")
        } else {
            first.message.clone()
        };
        let candidate = preferred[index]
            .iter()
            .copied()
            .chain(1024..=65535)
            .find(|port| {
                if used.contains(port) {
                    return false;
                }
                let result = check(*port);
                result.status == "free"
            });
        if let Some(port) = candidate {
            selected[index] = port;
            used.insert(port);
            switched.push(SwitchedPort {
                service: services[index].to_string(),
                old_port: original,
                new_port: port,
                reason,
            });
        } else {
            selected[index] = original;
            used.insert(original);
        }
    }
    (selected, switched)
}

#[cfg(windows)]
pub(crate) fn auto_switch_scraper_ports(
    ports: [u16; 2],
) -> Result<([u16; 2], Vec<SwitchedPort>), String> {
    let reserved = lmm_reserved_ports();
    let excluded = windows_excluded_port_ranges();
    let managed = managed_container_ports();
    Ok(choose_ports_with(ports, |port| {
        evaluate_single_port(port, &reserved, &excluded, &managed, tcp_port_is_bindable(port))
    }))
}

pub(crate) fn normalize_container_proxy_url(proxy_url: &str) -> Result<Option<String>, String> {
    let trimmed = proxy_url.trim();
    if trimmed.is_empty() {
        return Ok(None);
    }
    if trimmed.chars().any(|c| c.is_whitespace() || c.is_control()) {
        return Err("代理地址不能包含空格或控制字符。".into());
    }
    let Some((scheme, rest)) = trimmed.split_once("://") else {
        return Err("代理地址必须以 http:// 或 https:// 开头。".into());
    };
    let scheme_lower = scheme.to_ascii_lowercase();
    if scheme_lower != "http" && scheme_lower != "https" {
        return Err("代理地址仅支持 http:// 或 https:// 协议（不支持 socks5://）。".into());
    }
    let split_idx = rest.find(['/', '?', '#']).unwrap_or(rest.len());
    let (authority, suffix) = rest.split_at(split_idx);
    if authority.is_empty() {
        return Err("代理地址缺少主机名或端口。".into());
    }
    let (userinfo, host_port) = match authority.rsplit_once('@') {
        Some((u, h)) => (Some(u), h),
        None => (None, authority),
    };
    let (host, port_part) = if host_port.starts_with('[') {
        match host_port.find(']') {
            Some(end) => (&host_port[..=end], &host_port[end + 1..]),
            None => return Err("代理地址 IPv6 主机格式无效。".into()),
        }
    } else if let Some((h, _p)) = host_port.split_once(':') {
        (h, &host_port[h.len()..])
    } else {
        (host_port, "")
    };
    if host.is_empty() {
        return Err("代理地址缺少主机名。".into());
    }
    let container_host = if host.eq_ignore_ascii_case("127.0.0.1")
        || host.eq_ignore_ascii_case("localhost")
        || host == "[::1]"
    {
        "host.docker.internal"
    } else {
        host
    };
    let mut out = format!("{scheme_lower}://");
    if let Some(u) = userinfo {
        out.push_str(u);
        out.push('@');
    }
    out.push_str(container_host);
    out.push_str(port_part);
    out.push_str(suffix);
    Ok(Some(out))
}

pub(crate) fn render_local_scraper_compose_with_ports(
    amane_port: u16,
    meta_tube_port: u16,
) -> String {
    format!(
        concat!(
            "name: lmm-scrapers\n\n",
            "services:\n",
            "  amane:\n",
            "    image: ghcr.io/sqzw-x/amane:latest\n",
            "    container_name: lmm-amane\n",
            "    restart: unless-stopped\n",
            "    labels:\n",
            "      lmm.managed: \"true\"\n",
            "    ports:\n",
            "      - \"127.0.0.1:{amane_port}:8000\"\n",
            "    environment:\n",
            "      AMANE_DATA_DIR: /data\n",
            "      AMANE_LOG_DIR: /data/logs\n",
            "      HTTP_PROXY: ${{SCRAPER_PROXY:-}}\n",
            "      HTTPS_PROXY: ${{SCRAPER_PROXY:-}}\n",
            "      ALL_PROXY: ${{SCRAPER_PROXY:-}}\n",
            "      http_proxy: ${{SCRAPER_PROXY:-}}\n",
            "      https_proxy: ${{SCRAPER_PROXY:-}}\n",
            "      NO_PROXY: localhost,127.0.0.1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,host.docker.internal\n",
            "      no_proxy: localhost,127.0.0.1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,host.docker.internal\n",
            "      TZ: Asia/Shanghai\n",
            "    extra_hosts:\n",
            "      - \"host.docker.internal:host-gateway\"\n",
            "    volumes:\n",
            "      - \"./amane-data:/data\"\n",
            "    healthcheck:\n",
            "      test: [\"CMD\", \"python\", \"-c\", \"import urllib.request; urllib.request.urlopen('http://127.0.0.1:8000/api/health', timeout=3)\"]\n",
            "      interval: 15s\n",
            "      timeout: 5s\n",
            "      retries: 6\n",
            "      start_period: 20s\n\n",
            "  metatube:\n",
            "    image: ghcr.io/metatube-community/metatube-server:latest\n",
            "    container_name: lmm-metatube\n",
            "    restart: unless-stopped\n",
            "    labels:\n",
            "      lmm.managed: \"true\"\n",
            "    command: [\"-dsn\", \"/config/metatube.db\", \"-db-auto-migrate\"]\n",
            "    ports:\n",
            "      - \"127.0.0.1:{meta_tube_port}:8080\"\n",
            "    environment:\n",
            "      PORT: \"8080\"\n",
            "      HTTP_PROXY: ${{SCRAPER_PROXY:-}}\n",
            "      HTTPS_PROXY: ${{SCRAPER_PROXY:-}}\n",
            "      ALL_PROXY: ${{SCRAPER_PROXY:-}}\n",
            "      http_proxy: ${{SCRAPER_PROXY:-}}\n",
            "      https_proxy: ${{SCRAPER_PROXY:-}}\n",
            "      NO_PROXY: localhost,127.0.0.1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,host.docker.internal\n",
            "      no_proxy: localhost,127.0.0.1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,host.docker.internal\n",
            "      TZ: Asia/Shanghai\n",
            "    extra_hosts:\n",
            "      - \"host.docker.internal:host-gateway\"\n",
            "    volumes:\n",
            "      - \"./metatube-data:/config\"\n",
            "    healthcheck:\n",
            "      test: [\"CMD-SHELL\", \"unset http_proxy HTTP_PROXY https_proxy HTTPS_PROXY all_proxy ALL_PROXY && wget -qO- http://127.0.0.1:8080/ >/dev/null || exit 1\"]\n",
            "      interval: 15s\n",
            "      timeout: 5s\n",
            "      retries: 6\n",
            "      start_period: 20s\n",
        ),
        amane_port = amane_port,
        meta_tube_port = meta_tube_port,
    )
}

#[cfg(test)]
pub(crate) fn render_local_scraper_compose() -> String {
    render_local_scraper_compose_with_ports(
        DEFAULT_AMANE_PORT,
        DEFAULT_METATUBE_PORT,
    )
}

pub(crate) fn escape_compose_env_value(raw: &str) -> String {
    raw.trim().replace('$', "$$")
}

pub(crate) fn unescape_compose_env_value(raw: &str) -> String {
    raw.trim()
        .trim_matches('"')
        .trim_matches('\'')
        .replace("$$", "$")
}

#[cfg(test)]
pub(crate) fn render_local_scraper_env(container_proxy: Option<&str>) -> String {
    let val = escape_compose_env_value(container_proxy.unwrap_or(""));
    format!("SCRAPER_PROXY={val}\n")
}

pub(crate) fn render_local_scraper_env_with_ports(
    container_proxy: Option<&str>,
    amane_port: u16,
    meta_tube_port: u16,
) -> String {
    let val = escape_compose_env_value(container_proxy.unwrap_or(""));
    format!(
        "SCRAPER_PROXY={val}\nAMANE_PORT={amane_port}\nMETATUBE_PORT={meta_tube_port}\n"
    )
}

pub(crate) fn cleanup_legacy_javinizer_in_stack(stack: &Path, docker_running: bool) -> bool {
    let mut cleaned = false;
    let compose_path = stack.join("docker-compose.yml");
    let env_path = stack.join(".env");
    let env_text = fs::read_to_string(&env_path).unwrap_or_default();
    let amane_port = read_port_from_env(&env_text, "AMANE_PORT", DEFAULT_AMANE_PORT);
    let meta_tube_port = read_port_from_env(&env_text, "METATUBE_PORT", DEFAULT_METATUBE_PORT);
    let proxy = read_configured_proxy_from_env(&env_text);

    if let Ok(compose_text) = fs::read_to_string(&compose_path) {
        if compose_text.contains("lmm-javinizer") || compose_text.contains("\n  javinizer:") {
            if fs::write(
                &compose_path,
                render_local_scraper_compose_with_ports(amane_port, meta_tube_port),
            )
            .is_ok()
            {
                cleaned = true;
            }
        }
    }

    if env_text.lines().any(|line| line.trim_start().starts_with("JAVINIZER_PORT=")) {
        if fs::write(
            &env_path,
            render_local_scraper_env_with_ports(
                if proxy.is_empty() { None } else { Some(proxy.as_str()) },
                amane_port,
                meta_tube_port,
            ),
        )
        .is_ok()
        {
            cleaned = true;
        }
    }

    #[cfg(windows)]
    if docker_running {
        if inspect_docker_container("lmm-javinizer").0 {
            let _ = run_docker_command_short(None, &["rm", "-f", "lmm-javinizer"]);
            cleaned = true;
        }
        if inspect_docker_image_exists("ghcr.io/javinizer/javinizer-go:latest") {
            let _ = run_docker_command_short(None, &["image", "rm", "ghcr.io/javinizer/javinizer-go:latest"]);
            cleaned = true;
        }
    }
    #[cfg(not(windows))]
    let _ = docker_running;

    let javinizer_data = stack.join("javinizer-data");
    if javinizer_data.exists() {
        let _ = fs::remove_dir_all(&javinizer_data);
        cleaned = true;
    }

    cleaned
}

pub(crate) fn read_configured_proxy_from_env(content: &str) -> String {
    for line in content.lines() {
        let trimmed = line.trim();
        if let Some(value) = trimmed.strip_prefix("SCRAPER_PROXY=") {
            return unescape_compose_env_value(value);
        }
    }
    String::new()
}

pub(crate) fn read_port_from_env(content: &str, key: &str, default_port: u16) -> u16 {
    let prefix = format!("{key}=");
    for line in content.lines() {
        let trimmed = line.trim();
        if let Some(value) = trimmed.strip_prefix(&prefix) {
            let cleaned = value.trim().trim_matches('"').trim_matches('\'');
            if let Ok(port) = cleaned.parse::<u16>() {
                if port >= 1024 {
                    return port;
                }
            }
        }
    }
    default_port
}

pub(crate) fn is_http_ready_status(buf: &[u8]) -> bool {
    let text = String::from_utf8_lossy(buf);
    let first_line = text.lines().next().unwrap_or("");
    if !first_line.starts_with("HTTP/") {
        return false;
    }
    first_line
        .split_whitespace()
        .nth(1)
        .and_then(|code| code.parse::<u16>().ok())
        .is_some_and(|code| (100..500).contains(&code))
}

pub(crate) fn parse_reg_query_value(stdout: &str, value_name: &str) -> Option<String> {
    let target = value_name.trim().to_ascii_lowercase();
    for line in stdout.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty() {
            continue;
        }
        let Some((name_part, rest)) = trimmed.split_once(char::is_whitespace) else {
            continue;
        };
        if !name_part.eq_ignore_ascii_case(&target) {
            continue;
        }
        let rest_trimmed = rest.trim_start();
        for reg_type in ["REG_SZ", "REG_EXPAND_SZ"] {
            if let Some(after_type) = rest_trimmed.strip_prefix(reg_type) {
                if after_type.starts_with(char::is_whitespace) {
                    let val = after_type.trim().trim_matches('"').trim();
                    if !val.is_empty() {
                        return Some(val.to_string());
                    }
                }
            }
        }
    }
    None
}

pub(crate) fn docker_install_root_from_cli(cli_path: &Path) -> Option<PathBuf> {
    let bin_dir = cli_path.parent()?;
    let resources_dir = bin_dir.parent()?;
    let install_root = resources_dir.parent()?;
    if bin_dir.file_name().and_then(|n| n.to_str()).is_some_and(|n| n.eq_ignore_ascii_case("bin"))
        && resources_dir.file_name().and_then(|n| n.to_str()).is_some_and(|n| n.eq_ignore_ascii_case("resources"))
    {
        return Some(install_root.to_path_buf());
    }
    None
}

pub(crate) fn collect_docker_install_roots(
    cli_in_path: Option<&Path>,
    registry_roots: &[String],
    program_files: Option<&str>,
    program_files_x86: Option<&str>,
    local_app_data: Option<&str>,
) -> Vec<PathBuf> {
    let mut roots = Vec::new();
    let mut seen = HashSet::new();
    let mut push_unique = |candidate: PathBuf| {
        let key = candidate.to_string_lossy().to_ascii_lowercase();
        if !key.is_empty() && seen.insert(key) {
            roots.push(candidate);
        }
    };
    if let Some(cli) = cli_in_path {
        if let Some(root) = docker_install_root_from_cli(cli) {
            push_unique(root);
        }
    }
    for raw in registry_roots {
        let trimmed = raw.trim().trim_matches('"');
        if !trimmed.is_empty() {
            push_unique(PathBuf::from(trimmed));
        }
    }
    for root in [program_files, program_files_x86].into_iter().flatten() {
        let trimmed = root.trim();
        if !trimmed.is_empty() {
            push_unique(PathBuf::from(trimmed).join("Docker").join("Docker"));
        }
    }
    if let Some(local) = local_app_data {
        let trimmed = local.trim();
        if !trimmed.is_empty() {
            push_unique(PathBuf::from(trimmed).join("Docker"));
        }
    }
    roots
}

pub(crate) fn find_docker_desktop_in_roots(roots: &[PathBuf]) -> Option<PathBuf> {
    roots
        .iter()
        .map(|root| root.join("Docker Desktop.exe"))
        .find(|path| path.is_file())
}

pub(crate) fn find_docker_cli_in_roots(roots: &[PathBuf]) -> Option<PathBuf> {
    roots
        .iter()
        .map(|root| root.join("resources").join("bin").join("docker.exe"))
        .find(|path| path.is_file())
}

pub(crate) fn parse_docker_inspect_running_status(raw: &str) -> (bool, bool, String) {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return (false, false, "未创建".into());
    }
    let mut parts = trimmed.splitn(2, '|');
    let running_str = parts.next().unwrap_or("").trim();
    let status_str = parts.next().unwrap_or("").trim();
    let running = running_str.eq_ignore_ascii_case("true");
    let display = if status_str.is_empty() {
        if running { "running".into() } else { "exited".into() }
    } else {
        status_str.to_string()
    };
    (true, running, display)
}

pub(crate) fn scraper_stack_dir(app: &AppHandle) -> Result<PathBuf, String> {
    if let Some(base) = portable_data_base() {
        return Ok(base.join("scrapers"));
    }
    let local_dir = app
        .path()
        .app_local_data_dir()
        .map_err(|error| format!("无法定位本机应用数据目录：{error}"))?;
    Ok(local_dir
        .parent()
        .map(|p| p.join("LocalMediaManagerScrapers"))
        .unwrap_or_else(|| local_dir.join("LocalMediaManagerScrapers")))
}

pub(crate) fn ensure_desktop_local_mode(app: &AppHandle) -> Result<(), String> {
    let runtime = read_runtime(app);
    let remote = runtime.server_mode.eq_ignore_ascii_case("Remote")
        || std::env::var("LMM_REMOTE_SERVER_URL")
            .ok()
            .filter(|v| !v.trim().is_empty())
            .is_some();
    if remote {
        return Err("仅 Windows 桌面端本机模式支持本机 Docker 刮削服务管理。".into());
    }
    Ok(())
}

#[cfg(windows)]
pub(crate) fn find_executable_in_path(name: &str) -> Option<PathBuf> {
    let path_var = std::env::var_os("PATH")?;
    for dir in std::env::split_paths(&path_var) {
        if dir.as_os_str().is_empty() {
            continue;
        }
        let candidate = dir.join(name);
        if candidate.is_file() {
            return Some(candidate);
        }
    }
    None
}

#[cfg(windows)]
pub(crate) fn query_windows_registry_value(key: &str, value_name: &str) -> Option<String> {
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    let out = Command::new("reg.exe")
        .args(["query", key, "/v", value_name])
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .ok()?;
    if !out.status.success() {
        return None;
    }
    let text = String::from_utf8_lossy(&out.stdout);
    parse_reg_query_value(&text, value_name)
}

#[cfg(windows)]
pub(crate) fn discover_docker_install_roots() -> Vec<PathBuf> {
    let cli_in_path = find_executable_in_path("docker.exe");
    let mut registry_roots = Vec::new();
    for (key, value_name) in [
        (r"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Docker Desktop", "InstallLocation"),
        (r"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Docker Desktop", "InstallLocation"),
        (r"HKLM\SOFTWARE\Docker Inc.\Docker\1.0", "AppPath"),
    ] {
        if let Some(val) = query_windows_registry_value(key, value_name) {
            registry_roots.push(val);
        }
    }
    let program_files = std::env::var("ProgramFiles").ok();
    let program_files_x86 = std::env::var("ProgramFiles(x86)").ok();
    let local_app_data = std::env::var("LOCALAPPDATA").ok();
    collect_docker_install_roots(
        cli_in_path.as_deref(),
        &registry_roots,
        program_files.as_deref(),
        program_files_x86.as_deref(),
        local_app_data.as_deref(),
    )
}

#[cfg(windows)]
pub(crate) fn resolve_docker_cli_executable() -> PathBuf {
    if let Some(cli) = find_executable_in_path("docker.exe") {
        return cli;
    }
    if let Some(cli) = find_docker_cli_in_roots(&discover_docker_install_roots()) {
        return cli;
    }
    PathBuf::from("docker")
}

/// Run a process with a hard wall-clock timeout. `Command::output` waits forever
/// when Docker Desktop or WSL is wedged, which previously left Tauri IPC hanging.
pub(crate) fn run_process_with_timeout(
    mut cmd: Command,
    timeout: Duration,
) -> Result<std::process::Output, std::io::Error> {
    let mut child = cmd.spawn()?;
    let stdout = child.stdout.take();
    let stderr = child.stderr.take();
    let stdout_reader = stdout.map(|mut stream| {
        thread::spawn(move || {
            let mut buffer = Vec::new();
            let _ = stream.read_to_end(&mut buffer);
            buffer
        })
    });
    let stderr_reader = stderr.map(|mut stream| {
        thread::spawn(move || {
            let mut buffer = Vec::new();
            let _ = stream.read_to_end(&mut buffer);
            buffer
        })
    });
    let deadline = Instant::now() + timeout;
    let status = loop {
        match child.try_wait()? {
            Some(status) => break status,
            None if Instant::now() >= deadline => {
                let _ = child.kill();
                let _ = child.wait();
                let _ = stdout_reader.map(|reader| reader.join());
                let _ = stderr_reader.map(|reader| reader.join());
                return Err(std::io::Error::new(
                    std::io::ErrorKind::TimedOut,
                    format!("命令执行超过 {} 秒，已终止", timeout.as_secs()),
                ));
            }
            None => thread::sleep(Duration::from_millis(50)),
        }
    };
    let stdout = stdout_reader
        .and_then(|reader| reader.join().ok())
        .unwrap_or_default();
    let stderr = stderr_reader
        .and_then(|reader| reader.join().ok())
        .unwrap_or_default();
    Ok(std::process::Output {
        status,
        stdout,
        stderr,
    })
}

#[cfg(windows)]
pub(crate) fn run_docker_command(
    cwd: Option<&Path>,
    args: &[&str],
    timeout: Duration,
) -> Result<std::process::Output, std::io::Error> {
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    let docker_exe = resolve_docker_cli_executable();
    let mut cmd = Command::new(&docker_exe);
    cmd.args(args)
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .creation_flags(CREATE_NO_WINDOW);
    if let Some(bin_dir) = docker_exe.parent().filter(|p| !p.as_os_str().is_empty()) {
        let existing = std::env::var_os("PATH").unwrap_or_default();
        let mut dirs: Vec<PathBuf> = std::env::split_paths(&existing).collect();
        let bin_key = bin_dir.to_string_lossy().to_ascii_lowercase();
        if !dirs.iter().any(|d| d.to_string_lossy().to_ascii_lowercase() == bin_key) {
            dirs.insert(0, bin_dir.to_path_buf());
            if let Ok(joined) = std::env::join_paths(dirs) {
                cmd.env("PATH", joined);
            }
        }
    }
    if let Some(dir) = cwd {
        cmd.current_dir(dir);
    }
    run_process_with_timeout(cmd, timeout)
}

#[cfg(windows)]
pub(crate) fn run_docker_command_short(
    cwd: Option<&Path>,
    args: &[&str],
) -> Result<std::process::Output, std::io::Error> {
    run_docker_command(cwd, args, Duration::from_secs(12))
}

#[cfg(windows)]
pub(crate) fn run_docker_command_long(
    cwd: Option<&Path>,
    args: &[&str],
) -> Result<std::process::Output, std::io::Error> {
    run_docker_command(cwd, args, Duration::from_secs(600))
}

#[cfg(windows)]
pub(crate) fn run_docker_command_control(
    cwd: Option<&Path>,
    args: &[&str],
) -> Result<std::process::Output, std::io::Error> {
    run_docker_command(cwd, args, Duration::from_secs(120))
}

#[cfg(windows)]
pub(crate) fn inspect_docker_container(name: &str) -> (bool, bool, String) {
    match run_docker_command_short(
        None,
        &["inspect", "-f", "{{.State.Running}}|{{.State.Status}}", name],
    ) {
        Ok(out) if out.status.success() => {
            let text = String::from_utf8_lossy(&out.stdout);
            parse_docker_inspect_running_status(&text)
        }
        _ => (false, false, "未创建".into()),
    }
}

#[cfg(windows)]
pub(crate) fn docker_output_failure_text(output: &std::process::Output) -> String {
    let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
    if !stderr.is_empty() {
        return stderr;
    }
    String::from_utf8_lossy(&output.stdout).trim().to_string()
}

pub(crate) fn is_docker_permission_or_wsl_error(lower: &str) -> bool {
    lower.contains("access denied")
        || lower.contains("access is denied")
        || lower.contains("permission denied")
        || lower.contains("0x80070005")
        || lower.contains("wsl")
        || lower.contains("拒绝访问")
        || lower.contains("权限")
}

pub(crate) fn is_docker_daemon_stopped_error(lower: &str) -> bool {
    lower.contains("the system cannot find the file specified")
        || lower.contains("cannot find the file")
        || lower.contains("系统找不到指定的文件")
        || lower.contains("cannot connect to the docker daemon")
        || lower.contains("is the docker daemon running")
        || lower.contains("if the daemon is running")
        || lower.contains("failed to connect to the docker api")
        || lower.contains("error during connect")
        || lower.contains("dockerdesktoplinuxengine")
}

#[cfg(windows)]
pub(crate) fn environment_failure_state(message: &str) -> (&'static str, String, String) {
    let lower = message.to_ascii_lowercase();
    if is_docker_permission_or_wsl_error(&lower) {
        return (
            "permission_or_wsl_error",
            format!("Docker daemon 无法访问：{message}"),
            "请确认当前用户属于 docker-users 组、Docker Desktop 已启用 WSL2 集成，并重启 Docker Desktop。".into(),
        );
    }
    if is_docker_daemon_stopped_error(&lower) {
        return (
            "daemon_stopped",
            "Docker Desktop 已安装，但后台服务尚未启动。".into(),
            "请点击「一键启动 Docker Desktop」或手动打开 Docker Desktop，等待引擎就绪后点击「重新检测」。".into(),
        );
    }
    (
        "daemon_stopped",
        "Docker CLI 已找到，但 Docker daemon 未启动。".into(),
        "请先打开 Docker Desktop，等待鲸鱼图标变为运行中后点击「重新检测」。".into(),
    )
}

#[cfg(windows)]
pub(crate) fn container_mapped_port(name: &str, container_port: u16, fallback: u16) -> u16 {
    let Ok(out) = run_docker_command_short(None, &["port", name, &format!("{container_port}/tcp")]) else {
        return fallback;
    };
    if !out.status.success() {
        return fallback;
    }
    for line in String::from_utf8_lossy(&out.stdout).lines() {
        if let Some((_, port)) = line.trim().rsplit_once(':') {
            if let Ok(port) = port.parse::<u16>() {
                return port;
            }
        }
    }
    fallback
}

#[cfg(windows)]
#[cfg(windows)]
pub(crate) fn inspect_docker_image_exists(image: &str) -> bool {
    matches!(
        run_docker_command_short(None, &["image", "inspect", "--format", "{{.Id}}", image]),
        Ok(ref out) if out.status.success() && !String::from_utf8_lossy(&out.stdout).trim().is_empty()
    )
}

#[cfg(windows)]
pub(crate) fn log_docker_command_output(app: &AppHandle, action_label: &str, out: &std::process::Output) {
    let code = out.status.code().unwrap_or(-1);
    let stdout = redact_docker_log_line(&String::from_utf8_lossy(&out.stdout));
    let stderr = redact_docker_log_line(&String::from_utf8_lossy(&out.stderr));
    let combined = format!("{} {}", stdout.trim(), stderr.trim());
    let clipped: String = combined.trim().chars().take(1200).collect();
    append_desktop_log(
        app,
        &format!("docker_{action_label} exit_code={code} output={clipped}"),
    );
}

#[cfg(windows)]
pub(crate) fn inspect_local_docker_scrapers(app: &AppHandle, message: String) -> Result<LocalDockerScrapersStatus, String> {
    let stack = scraper_stack_dir(app)?;
    let compose_path = stack.join("docker-compose.yml");
    let env_path = stack.join(".env");
    let token_path = stack.join("amane-data").join("token");
    let amane_token = fs::read_to_string(&token_path)
        .map(|s| s.trim().to_string())
        .unwrap_or_default();
    let env_text = fs::read_to_string(&env_path).unwrap_or_default();
    let configured_proxy = read_configured_proxy_from_env(&env_text);
    let env_amane_port = read_port_from_env(&env_text, "AMANE_PORT", DEFAULT_AMANE_PORT);
    let env_meta_tube_port = read_port_from_env(&env_text, "METATUBE_PORT", DEFAULT_METATUBE_PORT);

    let mut status = LocalDockerScrapersStatus {
        docker_installed: false,
        docker_running: false,
        docker_version: String::new(),
        docker_desktop_installed: false,
        docker_compose_available: false,
        docker_compose_version: String::new(),
        environment_state: "not_installed".into(),
        environment_reason: String::new(),
        environment_hint: "请先安装并启动 Docker Desktop。".into(),
        stack_dir: stack.to_string_lossy().to_string(),
        compose_exists: compose_path.is_file(),
        amane_port: env_amane_port,
        amane_exists: false,
        amane_running: false,
        amane_status: "未创建".into(),
        amane_url: format!("http://127.0.0.1:{env_amane_port}/"),
        amane_token_ready: !amane_token.is_empty(),
        amane_token,
        meta_tube_port: env_meta_tube_port,
        meta_tube_exists: false,
        meta_tube_running: false,
        meta_tube_status: "未创建".into(),
        meta_tube_url: format!("http://127.0.0.1:{env_meta_tube_port}/"),
        amane_image_exists: false,
        meta_tube_image_exists: false,
        missing_images: Vec::new(),
        configured_proxy,
        switched_ports: Vec::new(),
        message,
    };

    let docker_cli_present = matches!(run_docker_command_short(None, &["--version"]), Ok(ref out) if out.status.success());
    let docker_app_present = find_docker_desktop_in_roots(&discover_docker_install_roots()).is_some();
    status.docker_desktop_installed = docker_app_present;
    if !docker_cli_present {
        status.environment_state = "not_installed".into();
        status.environment_reason = if docker_app_present {
            "已检测到 Docker Desktop，但未找到 Docker CLI，安装可能不完整。".into()
        } else {
            "未检测到 Docker Desktop / Docker CLI。".into()
        };
        status.environment_hint = "请安装 Docker Desktop，并在安装后重启本软件。".into();
        if status.message.is_empty() {
            status.message = status.environment_reason.clone();
        }
        return Ok(status);
    }
    status.docker_installed = true;
    if let Ok(version_out) = run_docker_command_short(None, &["--version"]) {
        if version_out.status.success() {
            status.docker_version = String::from_utf8_lossy(&version_out.stdout).trim().to_string();
        }
    }

    let info_out = run_docker_command_short(None, &["info", "--format", "{{.ServerVersion}}"]);
    match info_out {
        Ok(out) if out.status.success() => status.docker_running = true,
        Ok(out) => {
            let (state, reason, hint) = environment_failure_state(&docker_output_failure_text(&out));
            status.environment_state = state.into();
            status.environment_reason = reason;
            status.environment_hint = hint;
            if status.message.is_empty() {
                status.message = status.environment_reason.clone();
            }
            return Ok(status);
        }
        Err(error) => {
            status.environment_state = "daemon_stopped".into();
            status.environment_reason = format!("Docker daemon 检测失败：{error}");
            status.environment_hint = "请先打开 Docker Desktop，等待引擎就绪后重试。".into();
            if status.message.is_empty() {
                status.message = status.environment_reason.clone();
            }
            return Ok(status);
        }
    }

    let compose_out = run_docker_command_short(None, &["compose", "version"]);
    match compose_out {
        Ok(out) if out.status.success() => {
            status.docker_compose_available = true;
            status.docker_compose_version = String::from_utf8_lossy(&out.stdout).trim().to_string();
        }
        Ok(out) => {
            status.environment_state = "compose_missing".into();
            status.environment_reason = format!("Docker Compose v2 不可用：{}", docker_output_failure_text(&out));
            status.environment_hint = "请更新 Docker Desktop 到包含 Compose v2 的版本，然后重启本软件。".into();
            if status.message.is_empty() {
                status.message = status.environment_reason.clone();
            }
            return Ok(status);
        }
        Err(error) => {
            status.environment_state = "compose_missing".into();
            status.environment_reason = format!("Docker Compose v2 检测失败：{error}");
            status.environment_hint = "请检查 Docker Desktop 安装是否完整（Compose v2 插件）。".into();
            if status.message.is_empty() {
                status.message = status.environment_reason.clone();
            }
            return Ok(status);
        }
    }

    status.environment_state = "ready".into();
    status.environment_reason = "Docker、daemon 与 Compose v2 均可用。".into();
    status.environment_hint = "可以一键部署 Amane 与 MetaTube。".into();

    if cleanup_legacy_javinizer_in_stack(&stack, true) {
        append_desktop_log(app, "legacy_javinizer_auto_cleaned");
    }

    status.amane_image_exists = inspect_docker_image_exists("ghcr.io/sqzw-x/amane:latest");
    status.meta_tube_image_exists = inspect_docker_image_exists("ghcr.io/metatube-community/metatube-server:latest");
    let mut missing_images = Vec::new();
    if !status.amane_image_exists {
        missing_images.push("Amane".to_string());
    }
    if !status.meta_tube_image_exists {
        missing_images.push("MetaTube".to_string());
    }
    status.missing_images = missing_images;

    let (a_exists, a_run, a_st) = inspect_docker_container("lmm-amane");
    status.amane_exists = a_exists;
    status.amane_running = a_run;
    status.amane_status = a_st;
    status.amane_port = if a_exists { container_mapped_port("lmm-amane", 8000, env_amane_port) } else { env_amane_port };
    status.amane_url = format!("http://127.0.0.1:{}/", status.amane_port);

    let (m_exists, m_run, m_st) = inspect_docker_container("lmm-metatube");
    status.meta_tube_exists = m_exists;
    status.meta_tube_running = m_run;
    status.meta_tube_status = m_st;
    status.meta_tube_port = if m_exists { container_mapped_port("lmm-metatube", 8080, env_meta_tube_port) } else { env_meta_tube_port };
    status.meta_tube_url = format!("http://127.0.0.1:{}/", status.meta_tube_port);

    if status.message.is_empty() {
        status.message = if status.amane_running && status.meta_tube_running {
            "Amane 与 MetaTube 容器均在运行中。".into()
        } else if !status.missing_images.is_empty() {
            format!(
                "缺失镜像：{}。请点击「一键安装并接入」联网拉取，或在右下角「导入离线镜像 (.tar)」。",
                status.missing_images.join("、")
            )
        } else if status.compose_exists {
            "已生成本机刮削服务配置，可点击启动或一键安装。".into()
        } else {
            "Docker Desktop 已就绪，可点击「一键安装并接入」部署 Amane 与 MetaTube。".into()
        };
    }

    Ok(status)
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct DockerFailureInfo {
    pub(crate) kind: String,
    pub(crate) port: Option<u16>,
    pub(crate) message: String,
    pub(crate) hint: String,
}

pub(crate) fn extract_port_from_docker_text(text: &str) -> Option<u16> {
    for token in text.split(|character: char| {
        character.is_whitespace() || matches!(character, '"' | '\'' | ',' | ';' | ')' | '(')
    }) {
        if let Some((_, port)) = token.rsplit_once(':') {
            if let Ok(port) = port.parse::<u16>() {
                if (1024..=65535).contains(&port) {
                    return Some(port);
                }
            }
        }
    }
    None
}

pub(crate) fn classify_docker_failure(prefix: &str, msg: &str, exit_code: i32) -> DockerFailureInfo {
    let lower = msg.to_ascii_lowercase();
    let port = extract_port_from_docker_text(msg);
    if lower.contains("is already in use by container") || lower.contains("conflict. the container name") {
        return DockerFailureInfo {
            kind: "container_name_conflict".into(),
            port,
            message: format!("{prefix}：本机 Docker 已存在同名容器（lmm-amane 或 lmm-metatube）。"),
            hint: "请先在 Docker Desktop 删除旧的手动同名容器，再重新部署。".into(),
        };
    }
    if lower.contains("port is already allocated")
        || lower.contains("ports are not available")
        || lower.contains("address already in use")
        || lower.contains("only one usage of each socket address")
        || lower.contains("bind for")
    {
        let port_text = port.map(|value| format!("端口 {value} ")).unwrap_or_else(|| "目标端口 ".into());
        return DockerFailureInfo {
            kind: "port_conflict".into(),
            port,
            message: format!("{prefix}：{port_text}已被其他程序占用，Docker 无法绑定。"),
            hint: "请关闭占用该端口的程序，或让软件自动切换端口后重新部署；不要继续使用旧容器。".into(),
        };
    }
    if is_docker_permission_or_wsl_error(&lower) {
        return DockerFailureInfo {
            kind: "permission_or_wsl_error".into(),
            port,
            message: format!("{prefix}：Docker Desktop/WSL2 权限或发行版异常。"),
            hint: "请确认当前用户属于 docker-users 组，并在 Docker Desktop 中启用 WSL2 集成后重启。".into(),
        };
    }
    if is_docker_daemon_stopped_error(&lower) {
        return DockerFailureInfo {
            kind: "daemon_stopped".into(),
            port,
            message: format!("{prefix}：Docker Desktop 未启动，无法连接本机 Docker 引擎。"),
            hint: "请点击「一键启动 Docker Desktop」或手动打开 Docker Desktop，等待运行就绪后重试。".into(),
        };
    }
    let mut failed_images = Vec::new();
    if lower.contains("sqzw-x/amane") || lower.contains("amane:latest") || lower.contains("service \"amane\"") {
        failed_images.push("Amane (ghcr.io/sqzw-x/amane:latest)");
    }
    if lower.contains("metatube-server") || lower.contains("service \"metatube\"") {
        failed_images.push("MetaTube (ghcr.io/metatube-community/metatube-server:latest)");
    }
    let image_detail = if failed_images.is_empty() {
        "ghcr.io 镜像".to_string()
    } else {
        failed_images.join("、")
    };
    if lower.contains("failed to resolve reference")
        || lower.contains("pull access denied")
        || lower.contains("manifest unknown")
        || lower.contains("ghcr.io")
        || (lower.contains("timeout") && (lower.contains("registry") || lower.contains("pull")))
    {
        return DockerFailureInfo {
            kind: "image_pull_failed".into(),
            port,
            message: format!("{prefix}：镜像拉取失败，无法从 ghcr.io 拉取 {image_detail}（连接失败或超时）。"),
            hint: "两步解决：① 在 Docker Desktop 配置代理并开启代理软件「允许局域网连接」；② 或直接使用右下角「导入离线镜像 (.tar)」。".into(),
        };
    }
    if lower.contains("timeout")
        || lower.contains("timed out")
        || lower.contains("context deadline exceeded")
        || lower.contains("tls")
        || lower.contains("eof")
        || lower.contains("dial tcp")
        || lower.contains("connection refused")
    {
        return DockerFailureInfo {
            kind: "network_timeout".into(),
            port,
            message: format!("{prefix}：网络请求超时或连接失败（涉及 {image_detail}）。"),
            hint: "两步解决：① 在 Docker Desktop 配置代理并开启代理软件「允许局域网连接」；② 或直接使用右下角「导入离线镜像 (.tar)」。".into(),
        };
    }
    let clipped: String = msg.trim().chars().take(360).collect();
    DockerFailureInfo {
        kind: "unknown".into(),
        port,
        message: if clipped.is_empty() {
            format!("{prefix}（退出码 {exit_code}）")
        } else {
            format!("{prefix}：{clipped}")
        },
        hint: "请打开对应容器日志查看详细原因，或重新检测 Docker 环境。".into(),
    }
}

pub(crate) fn classify_docker_failure_message(prefix: &str, msg: &str, exit_code: i32) -> String {
    let info = classify_docker_failure(prefix, msg, exit_code);
    format!("{}；类型={}；{}", info.message, info.kind, info.hint)
}

pub(crate) fn format_docker_io_error(prefix: &str, error: &std::io::Error) -> String {
    if error.kind() == std::io::ErrorKind::TimedOut {
        return format!(
            "{prefix}：Docker 命令执行超时；类型=timeout；请检查 Docker Desktop/WSL 是否卡死，必要时重启 Docker Desktop 后重试。"
        );
    }
    classify_docker_failure_message(prefix, &error.to_string(), -1)
}

#[cfg(windows)]
pub(crate) fn format_docker_failure(prefix: &str, out: &std::process::Output) -> String {
    let err = String::from_utf8_lossy(&out.stderr).trim().to_string();
    let msg = if err.is_empty() {
        String::from_utf8_lossy(&out.stdout).trim().to_string()
    } else {
        err
    };
    classify_docker_failure_message(prefix, &msg, out.status.code().unwrap_or(-1))
}

#[cfg(windows)]
pub(crate) fn wait_local_http_ready(port: u16, path: &str, timeout: Duration) -> bool {
    let addr = SocketAddr::from(([127, 0, 0, 1], port));
    let deadline = Instant::now() + timeout;
    let request = format!("GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n");
    while Instant::now() < deadline {
        if let Ok(mut stream) = TcpStream::connect_timeout(&addr, Duration::from_secs(2)) {
            let _ = stream.set_read_timeout(Some(Duration::from_secs(2)));
            let _ = stream.set_write_timeout(Some(Duration::from_secs(2)));
            if stream.write_all(request.as_bytes()).is_ok() {
                let mut buf = [0u8; 64];
                if let Ok(n) = stream.read(&mut buf) {
                    if is_http_ready_status(&buf[..n]) {
                        return true;
                    }
                }
            }
        }
        thread::sleep(Duration::from_millis(500));
    }
    false
}

#[cfg(windows)]
pub(crate) fn wait_container_http_ready(
    container: &str,
    port: u16,
    path: &str,
    timeout: Duration,
) -> bool {
    let deadline = Instant::now() + timeout;
    let mut restart_streak = 0_u32;
    while Instant::now() < deadline {
        let (_, running, status) = inspect_docker_container(container);
        if !running {
            return false;
        }
        if status.eq_ignore_ascii_case("restarting") {
            restart_streak += 1;
            if restart_streak >= 2 {
                return false;
            }
        }
        if wait_local_http_ready(port, path, Duration::from_secs(2)) {
            return true;
        }
        thread::sleep(Duration::from_millis(500));
    }
    false
}

#[cfg(windows)]
pub(crate) fn wait_for_local_scrapers_ready(stack: &Path, amane_port: u16, meta_tube_port: u16) -> (bool, bool) {
    let (_, amane_running, _) = inspect_docker_container("lmm-amane");
    let (_, metatube_running, _) = inspect_docker_container("lmm-metatube");
    let amane_ready = if amane_running {
        let token_path = stack.join("amane-data").join("token");
        let deadline = Instant::now() + Duration::from_secs(20);
        while Instant::now() < deadline {
            if let Ok(tok) = fs::read_to_string(&token_path) {
                if !tok.trim().is_empty() {
                    break;
                }
            }
            if !inspect_docker_container("lmm-amane").1 {
                break;
            }
            thread::sleep(Duration::from_millis(500));
        }
        wait_container_http_ready("lmm-amane", amane_port, "/api/health", Duration::from_secs(20))
    } else {
        false
    };
    let metatube_ready = if metatube_running {
        wait_container_http_ready("lmm-metatube", meta_tube_port, "/", Duration::from_secs(30))
    } else {
        false
    };
    (amane_ready, metatube_ready)
}

#[tauri::command]
pub(crate) async fn get_local_docker_scrapers_status(app: AppHandle) -> Result<LocalDockerScrapersStatus, String> {
    ensure_desktop_local_mode(&app)?;
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || inspect_local_docker_scrapers(&app, String::new()))
            .await
            .map_err(|error| format!("检测本机 Docker 刮削服务状态异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        Err("仅 Windows 桌面端支持此功能。".into())
    }
}

#[tauri::command]
pub(crate) async fn check_local_scraper_ports(
    amane_port: u16,
    meta_tube_port: u16,
) -> Result<ScraperPortCheckResult, String> {
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            inspect_scraper_ports([amane_port, meta_tube_port])
        })
        .await
        .map_err(|error| format!("检测刮削端口异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = (amane_port, meta_tube_port);
        Err("仅 Windows 桌面端支持本机刮削端口检测。".into())
    }
}

pub(crate) fn redact_docker_log_line(line: &str) -> String {
    let mut result = line.to_string();
    for key in ["javinizer_session", "token", "password", "secret", "authorization"] {
        let mut search_from = 0;
        while let Some(found) = result[search_from..].to_ascii_lowercase().find(key) {
            let start = search_from + found;
            let tail = &result[start..];
            let Some(separator) = tail.find(['=', ':']) else {
                break;
            };
            let mut value_start = start + separator + 1;
            while value_start < result.len()
                && result.as_bytes()[value_start].is_ascii_whitespace()
            {
                value_start += 1;
            }
            if result[value_start..].to_ascii_lowercase().starts_with("bearer ") {
                value_start += "bearer ".len();
            }
            let value_end = result[value_start..]
                .find([' ', '\t', '\r', '\n', '&', ';'])
                .map(|offset| value_start + offset)
                .unwrap_or(result.len());
            if value_end > value_start {
                result.replace_range(value_start..value_end, "<redacted>");
            }
            search_from = start + key.len();
        }
    }
    result
}

#[tauri::command]
pub(crate) async fn get_local_docker_scraper_logs(
    service: String,
    tail: Option<u32>,
) -> Result<LocalDockerScraperLogs, String> {
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            let service_key = service.trim().to_ascii_lowercase();
            let container = match service_key.as_str() {
                "amane" => "lmm-amane",
                "metatube" | "meta_tube" => "lmm-metatube",
                _ => return Err("不支持的刮削服务名称。".into()),
            };
            let lines_requested = tail.unwrap_or(50).clamp(1, 500);
            let out = run_docker_command_short(
                None,
                &["logs", "--tail", &lines_requested.to_string(), container],
            )
            .map_err(|error| format!("读取 {container} 日志失败：{error}"))?;
            if !out.status.success() {
                return Ok(LocalDockerScraperLogs {
                    service: service_key,
                    lines: Vec::new(),
                    message: format!("读取容器日志失败：{}", docker_output_failure_text(&out)),
                });
            }
            let combined = format!(
                "{}{}",
                String::from_utf8_lossy(&out.stdout),
                String::from_utf8_lossy(&out.stderr)
            );
            let lines = combined
                .lines()
                .map(redact_docker_log_line)
                .filter(|line| !line.trim().is_empty())
                .collect::<Vec<_>>();
            Ok(LocalDockerScraperLogs {
                service: service_key,
                message: if lines.is_empty() { "暂无日志。".into() } else { format!("最近 {} 行日志（已脱敏）。", lines.len()) },
                lines,
            })
        })
        .await
        .map_err(|error| format!("读取本机刮削日志异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = (service, tail);
        Err("仅 Windows 桌面端支持读取本机刮削容器日志。".into())
    }
}

pub(crate) fn snapshot_optional_file(path: &Path) -> Option<Vec<u8>> {
    fs::read(path).ok()
}

pub(crate) fn restore_optional_file(path: &Path, snapshot: &Option<Vec<u8>>) {
    match snapshot {
        Some(bytes) => {
            let _ = fs::write(path, bytes);
        }
        None => {
            let _ = fs::remove_file(path);
        }
    }
}

pub(crate) const LOCAL_SCRAPER_IMAGES: [&str; 2] = [
    "ghcr.io/sqzw-x/amane:latest",
    "ghcr.io/metatube-community/metatube-server:latest",
];

pub(crate) const GHCR_CN_MIRRORS: [&str; 2] = [
    "ghcr.nju.edu.cn",
    "ghcr.m.daocloud.io",
];

pub(crate) fn rewrite_ghcr_mirror_image(image: &str, mirror_host: &str) -> Option<String> {
    let trimmed = image.trim();
    let suffix = trimmed.strip_prefix("ghcr.io/")?;
    let host = mirror_host.trim().trim_end_matches('/');
    if suffix.is_empty() || host.is_empty() {
        return None;
    }
    Some(format!("{host}/{suffix}"))
}

#[cfg(windows)]
pub(crate) fn pull_scraper_image_with_mirror_fallback(
    app: &AppHandle,
    stack: &Path,
    image: &str,
) -> Result<Option<&'static str>, String> {
    append_desktop_log(app, &format!("docker_pull_official_started image={image}"));
    let official_out = run_docker_command_long(Some(stack), &["pull", image]).map_err(|e| {
        let msg = format_docker_io_error("拉取镜像失败", &e);
        append_desktop_log(app, &format!("docker_pull_io_error image={image} {msg}"));
        msg
    })?;
    log_docker_command_output(app, &format!("pull_official:{image}"), &official_out);
    if official_out.status.success() {
        return Ok(None);
    }

    for mirror in GHCR_CN_MIRRORS {
        let Some(mirror_ref) = rewrite_ghcr_mirror_image(image, mirror) else {
            continue;
        };
        append_desktop_log(
            app,
            &format!("docker_pull_mirror_started image={image} mirror={mirror_ref}"),
        );
        let mirror_out = match run_docker_command_long(Some(stack), &["pull", &mirror_ref]) {
            Ok(out) => out,
            Err(e) => {
                append_desktop_log(
                    app,
                    &format!(
                        "docker_pull_mirror_io_error mirror={mirror_ref} {}",
                        redact_docker_log_line(&e.to_string())
                    ),
                );
                continue;
            }
        };
        log_docker_command_output(app, &format!("pull_mirror:{mirror}:{image}"), &mirror_out);
        if !mirror_out.status.success() {
            continue;
        }
        let tag_out = run_docker_command_short(Some(stack), &["tag", &mirror_ref, image])
            .map_err(|e| format_docker_io_error("镜像重命名 tag 失败", &e))?;
        log_docker_command_output(app, &format!("tag_mirror:{image}"), &tag_out);
        if !tag_out.status.success() {
            return Err(format_docker_failure("国内镜像重命名 tag 失败", &tag_out));
        }
        // Best-effort cleanup of the temporary mirror alias so docker images stays tidy.
        let _ = run_docker_command_short(Some(stack), &["rmi", &mirror_ref]);
        append_desktop_log(
            app,
            &format!("docker_pull_mirror_succeeded image={image} mirror={mirror}"),
        );
        return Ok(Some(mirror));
    }

    Err(format_docker_failure(
        &format!("拉取镜像失败（已尝试 ghcr.io 及国内镜像 {}）", GHCR_CN_MIRRORS.join(" / ")),
        &official_out,
    ))
}

#[tauri::command]
pub(crate) async fn deploy_local_docker_scrapers(
    app: AppHandle,
    proxy_url: Option<String>,
    pull_latest: Option<bool>,
    amane_port: Option<u16>,
    meta_tube_port: Option<u16>,
) -> Result<LocalDockerScrapersStatus, String> {
    ensure_desktop_local_mode(&app)?;
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            let (a_port, m_port) =
                validate_local_scraper_ports(amane_port, meta_tube_port)?;
            let container_proxy = normalize_container_proxy_url(proxy_url.as_deref().unwrap_or(""))?
                .or_else(|| Some("http://host.docker.internal:47839".to_string()));
            let version_ok = matches!(run_docker_command_short(None, &["--version"]), Ok(ref o) if o.status.success());
            if !version_ok {
                return Err("未检测到 Docker Desktop，请先安装 Docker Desktop 后重试。".into());
            }
            let info_ok = matches!(run_docker_command_short(None, &["info"]), Ok(ref o) if o.status.success());
            if !info_ok {
                return Err("Docker Desktop 未启动，请先打开 Docker Desktop 等待引擎就绪后再试。".into());
            }
            let compose_ok = matches!(run_docker_command_short(None, &["compose", "version"]), Ok(ref o) if o.status.success());
            if !compose_ok {
                return Err("当前 Docker 缺少 compose v2 插件，请更新 Docker Desktop 后重试。".into());
            }

            let initial_ports = [a_port, m_port];
            let port_result = inspect_scraper_ports(initial_ports)?;
            let (ports, switched_ports) = if port_result.all_valid {
                (initial_ports, Vec::new())
            } else {
                auto_switch_scraper_ports(initial_ports)?
            };
            let [a_port, m_port] = ports;

            let stack = scraper_stack_dir(&app)?;
            let _ = cleanup_legacy_javinizer_in_stack(&stack, true);
            let compose_path = stack.join("docker-compose.yml");
            let env_path = stack.join(".env");
            let compose_snapshot = snapshot_optional_file(&compose_path);
            let env_snapshot = snapshot_optional_file(&env_path);
            fs::create_dir_all(stack.join("amane-data"))
                .map_err(|e| format!("无法创建 Amane 数据目录：{e}"))?;
            fs::create_dir_all(stack.join("metatube-data"))
                .map_err(|e| format!("无法创建 MetaTube 数据目录：{e}"))?;

            let deploy_result = (|| -> Result<LocalDockerScrapersStatus, String> {
                fs::write(
                    &compose_path,
                    render_local_scraper_compose_with_ports(a_port, m_port),
                )
                .map_err(|e| format!("写入 docker-compose.yml 失败：{e}"))?;
                fs::write(
                    &env_path,
                    render_local_scraper_env_with_ports(container_proxy.as_deref(), a_port, m_port),
                )
                .map_err(|e| format!("写入 .env 失败：{e}"))?;

                let force_pull = pull_latest.unwrap_or(false);
                for image in LOCAL_SCRAPER_IMAGES {
                    if force_pull || !inspect_docker_image_exists(image) {
                        pull_scraper_image_with_mirror_fallback(&app, &stack, image)?;
                    }
                }

                append_desktop_log(&app, &format!("docker_deploy_up_started ports={a_port},{m_port}"));
                let up_out = run_docker_command_long(
                    Some(&stack),
                    &["compose", "up", "-d", "--force-recreate", "--remove-orphans"],
                )
                .map_err(|e| {
                    let msg = format_docker_io_error("启动刮削容器失败", &e);
                    append_desktop_log(&app, &format!("docker_up_io_error {msg}"));
                    msg
                })?;
                log_docker_command_output(&app, "compose_up", &up_out);
                if !up_out.status.success() {
                    return Err(format_docker_failure("启动刮削容器失败", &up_out));
                }

                let (amane_ready, metatube_ready) =
                    wait_for_local_scrapers_ready(&stack, a_port, m_port);
                append_desktop_log(&app, &format!("docker_deploy_ready amane={amane_ready} metatube={metatube_ready}"));

                let mut status = inspect_local_docker_scrapers(&app, String::new())?;
                status.switched_ports = switched_ports.clone();
                let msg = if status.amane_running && status.meta_tube_running {
                    if status.amane_token_ready && amane_ready && metatube_ready {
                        if switched_ports.is_empty() {
                            "已一键部署并启动 Amane 与 MetaTube，接口与 Token 均已就绪。".into()
                        } else {
                            format!(
                                "检测到端口冲突，已自动切换 {} 个端口并重建容器；接口与 Token 均已就绪。",
                                switched_ports.len()
                            )
                        }
                    } else {
                        "容器已启动，服务仍在预热或等待 Token。".into()
                    }
                } else {
                    "部署命令已执行，但仍有容器未运行。".into()
                };
                status.message = msg;
                Ok(status)
            })();

            if deploy_result.is_err() {
                restore_optional_file(&compose_path, &compose_snapshot);
                restore_optional_file(&env_path, &env_snapshot);
            }
            deploy_result
        })
        .await
        .map_err(|error| format!("部署本机 Docker 刮削服务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = (proxy_url, pull_latest, amane_port, meta_tube_port);
        Err("仅 Windows 桌面端支持此功能。".into())
    }
}

#[cfg(windows)]
#[cfg(test)]
pub(crate) fn docker_desktop_candidates(program_files: Option<&str>, program_files_x86: Option<&str>, local_app_data: Option<&str>) -> Vec<PathBuf> {
    let mut candidates = Vec::new();
    for root in [program_files, program_files_x86].into_iter().flatten() {
        let trimmed = root.trim();
        if !trimmed.is_empty() {
            candidates.push(PathBuf::from(trimmed).join("Docker").join("Docker").join("Docker Desktop.exe"));
        }
    }
    if let Some(local) = local_app_data {
        let trimmed = local.trim();
        if !trimmed.is_empty() {
            candidates.push(PathBuf::from(trimmed).join("Docker").join("Docker Desktop.exe"));
        }
    }
    candidates
}

#[cfg(windows)]
#[cfg(test)]
pub(crate) fn find_docker_desktop_executable_in(candidates: &[PathBuf]) -> Option<PathBuf> {
    candidates.iter().find(|path| path.is_file()).cloned()
}

#[tauri::command]
pub(crate) async fn launch_docker_desktop(app: AppHandle) -> Result<String, String> {
    ensure_desktop_local_mode(&app)?;
    #[cfg(windows)]
    {
        let Some(exe) = find_docker_desktop_in_roots(&discover_docker_install_roots()) else {
            return Err("未找到 Docker Desktop.exe（已检查当前安装目录及默认路径），请先安装 Docker Desktop 或从开始菜单手动打开。".into());
        };
        Command::new(&exe)
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .map_err(|error| format!("启动 Docker Desktop 失败：{error}"))?;
        Ok("正在启动 Docker Desktop，软件将自动等待后台服务就绪。".into())
    }
    #[cfg(not(windows))]
    {
        Err("仅 Windows 桌面端支持启动 Docker Desktop。".into())
    }
}

#[tauri::command]
pub(crate) async fn control_local_docker_scrapers(
    app: AppHandle,
    action: String,
) -> Result<LocalDockerScrapersStatus, String> {
    ensure_desktop_local_mode(&app)?;
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            let stack = scraper_stack_dir(&app)?;
            if !stack.join("docker-compose.yml").is_file() {
                return Err("尚未生成本机刮削服务配置，请先点击「一键安装并接入」。".into());
            }
            let info_ok = matches!(run_docker_command_short(None, &["info"]), Ok(ref o) if o.status.success());
            if !info_ok {
                return Err("Docker Desktop 未启动，请先打开 Docker Desktop。".into());
            }
            let _ = cleanup_legacy_javinizer_in_stack(&stack, true);
            let env_text = fs::read_to_string(stack.join(".env")).unwrap_or_default();
            let mut a_port = read_port_from_env(&env_text, "AMANE_PORT", DEFAULT_AMANE_PORT);
            let mut m_port = read_port_from_env(&env_text, "METATUBE_PORT", DEFAULT_METATUBE_PORT);
            let mut switched_ports = Vec::new();
            let mut compose_snapshot = None;
            let mut env_snapshot = None;
            let mut files_rewritten = false;
            if action == "start" {
                let checks = inspect_scraper_ports([a_port, m_port])?;
                if !checks.all_valid {
                    let (ports, switched) = auto_switch_scraper_ports([a_port, m_port])?;
                    a_port = ports[0];
                    m_port = ports[1];
                    switched_ports = switched;
                }
                compose_snapshot = snapshot_optional_file(&stack.join("docker-compose.yml"));
                env_snapshot = snapshot_optional_file(&stack.join(".env"));
                let write_result = (|| -> Result<(), String> {
                    let existing_proxy = normalize_container_proxy_url(&read_configured_proxy_from_env(&env_text))?;
                    let proxy = Some(
                        existing_proxy
                            .filter(|val| val == "http://host.docker.internal:47839")
                            .unwrap_or_else(|| "http://host.docker.internal:47839".to_string()),
                    );
                    fs::write(
                        stack.join("docker-compose.yml"),
                        render_local_scraper_compose_with_ports(a_port, m_port),
                    )
                    .map_err(|e| format!("写入 docker-compose.yml 失败：{e}"))?;
                    fs::write(
                        stack.join(".env"),
                        render_local_scraper_env_with_ports(proxy.as_deref(), a_port, m_port),
                    )
                    .map_err(|e| format!("写入 .env 失败：{e}"))?;
                    Ok(())
                })();
                if let Err(error) = write_result {
                    restore_optional_file(&stack.join("docker-compose.yml"), &compose_snapshot);
                    restore_optional_file(&stack.join(".env"), &env_snapshot);
                    return Err(error);
                }
                files_rewritten = true;
            }
            let (args, label): (&[&str], &str) = match action.as_str() {
                "start" => (&["compose", "up", "-d", "--force-recreate", "--remove-orphans"], "已启动 Amane 与 MetaTube 容器。"),
                "stop" => (&["compose", "stop"], "已停止 Amane 与 MetaTube 容器。"),
                "restart" => (&["compose", "restart"], "已重启 Amane 与 MetaTube 容器。"),
                "remove" => (&["compose", "down", "--remove-orphans"], "已移除刮削容器（数据目录保留）。"),
                _ => return Err("不支持的 Docker 控制操作。".into()),
            };
            let out = run_docker_command_control(Some(&stack), args)
                .map_err(|e| format_docker_io_error("执行 Docker 操作失败", &e))?;
            log_docker_command_output(&app, &format!("control_{action}"), &out);
            if !out.status.success() {
                if action == "start" && files_rewritten {
                    restore_optional_file(&stack.join("docker-compose.yml"), &compose_snapshot);
                    restore_optional_file(&stack.join(".env"), &env_snapshot);
                }
                return Err(format_docker_failure("执行 Docker 操作失败", &out));
            }
            let final_message = if action == "start" || action == "restart" {
                let (amane_ready, metatube_ready) =
                    wait_for_local_scrapers_ready(&stack, a_port, m_port);
                let base = if amane_ready && metatube_ready {
                    format!("{label} 接口与 Token 已就绪。")
                } else {
                    format!("{label} 服务仍在预热，可稍后点「重新检测」。")
                };
                if switched_ports.is_empty() {
                    base
                } else {
                    format!("{base} 已自动切换 {} 个端口。", switched_ports.len())
                }
            } else {
                label.into()
            };
            let mut status = inspect_local_docker_scrapers(&app, final_message)?;
            status.switched_ports = switched_ports;
            Ok(status)
        })
        .await
        .map_err(|error| format!("控制本机 Docker 刮削服务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = action;
        Err("仅 Windows 桌面端支持此功能。".into())
    }
}

#[tauri::command]
pub(crate) async fn load_local_docker_scraper_archive(
    app: AppHandle,
    tar_path: String,
) -> Result<LocalDockerScrapersStatus, String> {
    ensure_desktop_local_mode(&app)?;
    #[cfg(windows)]
    {
        let path = PathBuf::from(tar_path.trim());
        if !app.state::<ApprovedDialogPaths>().is_read_approved(&path) {
            return Err("只能导入通过系统文件选择器选择的镜像归档。".into());
        }
        tauri::async_runtime::spawn_blocking(move || {
            if !path.is_file() {
                return Err("选择的镜像包文件不存在。".into());
            }
            let is_tar = path
                .extension()
                .and_then(|e| e.to_str())
                .is_some_and(|e| e.eq_ignore_ascii_case("tar"));
            if !is_tar {
                return Err("请选择 .tar 格式的 Docker 镜像离线包。".into());
            }
            let info_ok = matches!(run_docker_command_short(None, &["info"]), Ok(ref o) if o.status.success());
            if !info_ok {
                return Err("Docker Desktop 未启动，请先打开 Docker Desktop。".into());
            }
            let path_str = path.to_string_lossy().to_string();
            let out = run_docker_command_long(None, &["load", "-i", &path_str])
                .map_err(|e| format_docker_io_error("导入离线镜像失败", &e))?;
            log_docker_command_output(&app, "image_load", &out);
            if !out.status.success() {
                return Err(format_docker_failure("导入离线镜像失败", &out));
            }
            inspect_local_docker_scrapers(&app, "离线镜像导入成功，可直接点击「一键安装并接入」。".into())
        })
        .await
        .map_err(|error| format!("导入离线镜像任务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = tar_path;
        Err("仅 Windows 桌面端支持此功能。".into())
    }
}

#[tauri::command]
pub(crate) async fn collect_desktop_log_snapshot(app: AppHandle) -> Result<DesktopLogSnapshot, String> {
    tauri::async_runtime::spawn_blocking(move || {
        let runtime = read_runtime(&app);
        let runtime_mode = if runtime.server_mode.eq_ignore_ascii_case("Remote") {
            "Windows 桌面端（连接远程 NAS）".to_string()
        } else {
            "Windows 桌面端（本机模式）".to_string()
        };

        let log_path = desktop_log_path(&app);
        let desktop_log = fs::read_to_string(&log_path)
            .map(|content| {
                let tail: String = if content.len() > 262_144 {
                    content.chars().rev().take(262_144).collect::<String>().chars().rev().collect()
                } else {
                    content
                };
                tail.lines().map(redact_docker_log_line).collect::<Vec<_>>().join("\n")
            })
            .unwrap_or_else(|_| "(暂无 desktop.log 记录)".into());

        #[cfg(windows)]
        let docker_scrapers_report = {
            let mut report = String::new();
            match inspect_local_docker_scrapers(&app, String::new()) {
                Ok(st) => {
                    report.push_str(&format!(
                        "Docker 已安装: {} ({})\nDocker 运行中: {}\nCompose v2 可用: {} ({})\n环境状态: {} ({})\n",
                        st.docker_installed, st.docker_version, st.docker_running,
                        st.docker_compose_available, st.docker_compose_version,
                        st.environment_state, st.environment_reason
                    ));
                    if !st.docker_running {
                        report.push_str("提示: Docker Desktop 未启动。\n");
                    } else {
                        report.push_str(&format!(
                            "Amane: image={}, exists={}, running={}, status={}, port={}, tokenReady={}\n",
                            st.amane_image_exists, st.amane_exists, st.amane_running, st.amane_status, st.amane_port, st.amane_token_ready
                        ));
                        report.push_str(&format!(
                            "MetaTube: image={}, exists={}, running={}, status={}, port={}\n",
                            st.meta_tube_image_exists, st.meta_tube_exists, st.meta_tube_running, st.meta_tube_status, st.meta_tube_port
                        ));
                        if !st.missing_images.is_empty() {
                            report.push_str(&format!("缺失镜像: {}\n", st.missing_images.join("、")));
                        }
                    }

                    if let Ok(stack) = scraper_stack_dir(&app) {
                        let compose_path = stack.join("docker-compose.yml");
                        if let Ok(compose_text) = fs::read_to_string(&compose_path) {
                            report.push_str("\n--- docker-compose.yml (脱敏) ---\n");
                            for line in compose_text.lines() {
                                report.push_str(&redact_docker_log_line(line));
                                report.push('\n');
                            }
                        }
                        report.push_str("\n--- 数据目录文件清单（仅文件名与大小） ---\n");
                        for sub in ["amane-data", "metatube-data"] {
                            let dir = stack.join(sub);
                            report.push_str(&format!("[{sub}]\n"));
                            if let Ok(entries) = fs::read_dir(&dir) {
                                for entry in entries.flatten().take(50) {
                                    let name = entry.file_name().to_string_lossy().to_string();
                                    let size = entry.metadata().map(|m| m.len()).unwrap_or(0);
                                    report.push_str(&format!("  - {name} ({size} bytes)\n"));
                                }
                            } else {
                                report.push_str("  (目录不存在)\n");
                            }
                        }
                    }

                    if st.docker_running {
                        for (label, container) in [
                            ("amane", "lmm-amane"),
                            ("metatube", "lmm-metatube"),
                        ] {
                            report.push_str(&format!("\n--- {label} ({container}) 最近 150 行脱敏日志 ---\n"));
                            match run_docker_command_short(None, &["logs", "--tail", "150", container]) {
                                Ok(out) if out.status.success() => {
                                    let text = format!(
                                        "{}{}",
                                        String::from_utf8_lossy(&out.stdout),
                                        String::from_utf8_lossy(&out.stderr)
                                    );
                                    for line in text.lines().filter(|l| !l.trim().is_empty()) {
                                        report.push_str(&redact_docker_log_line(line));
                                        report.push('\n');
                                    }
                                }
                                Ok(out) => {
                                    report.push_str(&format!("  (读取失败: {})\n", redact_docker_log_line(&docker_output_failure_text(&out))));
                                }
                                Err(err) => {
                                    report.push_str(&format!("  (未创建或读取异常: {err})\n"));
                                }
                            }
                        }
                    }
                }
                Err(err) => {
                    report.push_str(&format!("采集本机 Docker 状态失败: {err}\n"));
                }
            }
            report
        };
        #[cfg(not(windows))]
        let docker_scrapers_report = String::new();

        Ok(DesktopLogSnapshot {
            desktop_log,
            docker_scrapers_report,
            runtime_mode,
        })
    })
    .await
    .map_err(|error| format!("采集桌面端日志快照失败：{error}"))?
}

