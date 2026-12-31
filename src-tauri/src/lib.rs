use std::{
    collections::HashSet,
    ffi::OsString,
    fs::{self, OpenOptions},
    io::{Read, Write},
    net::{SocketAddr, TcpListener, TcpStream},
    path::{Path, PathBuf},
    process::{Child, Command, Stdio},
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, AtomicIsize, Ordering},
    },
    thread,
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
use serde::{Deserialize, Serialize};
use tauri::{
    AppHandle, Emitter, Manager, RunEvent,
    ipc::{InvokeBody, Request, Response},
    menu::{Menu, MenuItem},
    tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent},
};
use uuid::Uuid;

#[cfg(windows)]
use std::os::windows::io::AsRawHandle;
#[cfg(windows)]
use std::os::windows::process::CommandExt;

mod playback_relay;
mod docker_scrapers;
use docker_scrapers::*;

struct BridgeProcess(Mutex<Option<Child>>);
struct BridgeSessionToken(Mutex<String>);
struct BridgeLifecycle(Mutex<()>);
#[derive(Default)]
struct StartupWindowRevealState {
    revealed: bool,
    pending_maximize: bool,
}
struct StartupWindowReveal(Mutex<StartupWindowRevealState>);
static APP_EXITING: AtomicBool = AtomicBool::new(false);

#[cfg(windows)]
mod win_splash {
    use super::{AtomicBool, AtomicIsize, Ordering};
    use std::{mem::size_of, ptr, thread};
    use windows_sys::Win32::{
        Foundation::{COLORREF, HWND, LPARAM, LRESULT, RECT, WPARAM},
        Graphics::Gdi::{
            BeginPaint, CLEARTYPE_QUALITY, CreateFontW, CreatePen, CreateRoundRectRgn,
            CreateSolidBrush, DeleteObject, DrawTextW, EndPaint, FillRect, GetStockObject,
            PAINTSTRUCT, PS_SOLID, RoundRect, SelectObject, SetBkMode, SetTextColor, SetWindowRgn,
            UpdateWindow, DEFAULT_CHARSET, DEFAULT_PITCH, DT_CENTER, DT_LEFT, DT_SINGLELINE,
            DT_VCENTER, FF_SWISS, FW_BOLD, FW_NORMAL, NULL_BRUSH, OUT_DEFAULT_PRECIS,
            CLIP_DEFAULT_PRECIS, TRANSPARENT,
        },
        System::LibraryLoader::GetModuleHandleW,
        UI::WindowsAndMessaging::{
            CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetMessageW,
            GetSystemMetrics, LoadCursorW, MSG, PostMessageW, PostQuitMessage, RegisterClassW,
            ShowWindow, TranslateMessage, CS_HREDRAW, CS_VREDRAW, IDC_ARROW, SM_CXSCREEN,
            SM_CYSCREEN, SW_SHOWNOACTIVATE, WM_CLOSE, WM_DESTROY, WM_ERASEBKGND, WM_PAINT,
            WNDCLASSW, WS_EX_TOOLWINDOW, WS_POPUP, WS_VISIBLE,
        },
    };

    static SPLASH_HWND: AtomicIsize = AtomicIsize::new(0);
    static SPLASH_CLOSED: AtomicBool = AtomicBool::new(false);

    fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
        (r as u32) | ((g as u32) << 8) | ((b as u32) << 16)
    }

    fn wide(text: &str) -> Vec<u16> {
        text.encode_utf16().chain(std::iter::once(0)).collect()
    }

    unsafe extern "system" fn splash_wnd_proc(
        hwnd: HWND,
        msg: u32,
        wparam: WPARAM,
        lparam: LPARAM,
    ) -> LRESULT {
        match msg {
            WM_ERASEBKGND => 1,
            WM_PAINT => unsafe {
                let mut ps: PAINTSTRUCT = std::mem::zeroed();
                let hdc = BeginPaint(hwnd, &mut ps);
                let rc = ps.rcPaint;
                let w = rc.right - rc.left;
                let h = rc.bottom - rc.top;

                // Deep slate card background (#0F172A)
                let bg = CreateSolidBrush(rgb(15, 23, 42));
                FillRect(hdc, &rc, bg);
                DeleteObject(bg as _);

                // Top brand accent strip (#2563EB)
                let strip_rc = RECT { left: 0, top: 0, right: w, bottom: 4 };
                let accent = CreateSolidBrush(rgb(37, 99, 235));
                FillRect(hdc, &strip_rc, accent);
                DeleteObject(accent as _);

                // Subtle 1px outer border (#1E293B)
                let border_pen = CreatePen(PS_SOLID, 1, rgb(30, 41, 59));
                let old_pen = SelectObject(hdc, border_pen as _);
                let old_brush = SelectObject(hdc, GetStockObject(NULL_BRUSH));
                RoundRect(hdc, 0, 0, w, h, 18, 18);
                SelectObject(hdc, old_brush);
                SelectObject(hdc, old_pen);
                DeleteObject(border_pen as _);

                // Brand badge tile on the left (#2563EB)
                let badge_brush = CreateSolidBrush(rgb(37, 99, 235));
                let badge_pen = CreatePen(PS_SOLID, 1, rgb(59, 130, 246));
                let prev_b = SelectObject(hdc, badge_brush as _);
                let prev_p = SelectObject(hdc, badge_pen as _);
                RoundRect(hdc, 28, 42, 76, 90, 14, 14);
                SelectObject(hdc, prev_b);
                SelectObject(hdc, prev_p);
                DeleteObject(badge_brush as _);
                DeleteObject(badge_pen as _);

                SetBkMode(hdc, TRANSPARENT as i32);
                let font_face = wide("Microsoft YaHei UI");

                // "LM" inside badge
                let badge_font = CreateFontW(
                    20, 0, 0, 0, FW_BOLD as i32, 0, 0, 0,
                    DEFAULT_CHARSET as u32, OUT_DEFAULT_PRECIS as u32,
                    CLIP_DEFAULT_PRECIS as u32, CLEARTYPE_QUALITY as u32,
                    (DEFAULT_PITCH | FF_SWISS) as u32, font_face.as_ptr(),
                );
                let old_f = SelectObject(hdc, badge_font as _);
                SetTextColor(hdc, rgb(255, 255, 255));
                let mut badge_rc = RECT { left: 28, top: 42, right: 76, bottom: 90 };
                let badge_txt = wide("LM");
                DrawTextW(hdc, badge_txt.as_ptr(), -1, &mut badge_rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
                SelectObject(hdc, old_f);
                DeleteObject(badge_font as _);

                // Main title
                let title_font = CreateFontW(
                    22, 0, 0, 0, FW_BOLD as i32, 0, 0, 0,
                    DEFAULT_CHARSET as u32, OUT_DEFAULT_PRECIS as u32,
                    CLIP_DEFAULT_PRECIS as u32, CLEARTYPE_QUALITY as u32,
                    (DEFAULT_PITCH | FF_SWISS) as u32, font_face.as_ptr(),
                );
                let old_f = SelectObject(hdc, title_font as _);
                SetTextColor(hdc, rgb(248, 250, 252));
                let mut title_rc = RECT { left: 92, top: 38, right: w - 24, bottom: 68 };
                let title_txt = wide("Local Media Manager");
                DrawTextW(hdc, title_txt.as_ptr(), -1, &mut title_rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
                SelectObject(hdc, old_f);
                DeleteObject(title_font as _);

                // Subtitle
                let sub_font = CreateFontW(
                    15, 0, 0, 0, FW_NORMAL as i32, 0, 0, 0,
                    DEFAULT_CHARSET as u32, OUT_DEFAULT_PRECIS as u32,
                    CLIP_DEFAULT_PRECIS as u32, CLEARTYPE_QUALITY as u32,
                    (DEFAULT_PITCH | FF_SWISS) as u32, font_face.as_ptr(),
                );
                let old_f = SelectObject(hdc, sub_font as _);
                SetTextColor(hdc, rgb(148, 163, 184));
                let mut sub_rc = RECT { left: 92, top: 68, right: w - 24, bottom: 94 };
                let sub_txt = wide("正在初始化运行环境与本地服务，请稍候…");
                DrawTextW(hdc, sub_txt.as_ptr(), -1, &mut sub_rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

                // Subtle footer version
                SetTextColor(hdc, rgb(100, 116, 139));
                let mut ver_rc = RECT { left: 28, top: h - 32, right: w - 24, bottom: h - 12 };
                let ver_txt = wide(concat!("v", env!("CARGO_PKG_VERSION"), " · 本地优先多媒体管理"));
                DrawTextW(hdc, ver_txt.as_ptr(), -1, &mut ver_rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
                SelectObject(hdc, old_f);
                DeleteObject(sub_font as _);

                EndPaint(hwnd, &ps);
                0
            },
            WM_CLOSE => unsafe {
                DestroyWindow(hwnd);
                0
            },
            WM_DESTROY => unsafe {
                PostQuitMessage(0);
                0
            },
            _ => unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) },
        }
    }

    pub fn show() {
        if SPLASH_CLOSED.load(Ordering::SeqCst) {
            return;
        }
        thread::spawn(|| unsafe {
            if SPLASH_CLOSED.load(Ordering::SeqCst) {
                return;
            }
            let hinstance = GetModuleHandleW(ptr::null());
            let class_name = wide("LmmNativeSplashWindowClass");
            let wc = WNDCLASSW {
                style: CS_HREDRAW | CS_VREDRAW,
                lpfnWndProc: Some(splash_wnd_proc),
                cbClsExtra: 0,
                cbWndExtra: 0,
                hInstance: hinstance,
                hIcon: ptr::null_mut(),
                hCursor: LoadCursorW(ptr::null_mut(), IDC_ARROW),
                hbrBackground: ptr::null_mut(),
                lpszMenuName: ptr::null(),
                lpszClassName: class_name.as_ptr(),
            };
            let _ = RegisterClassW(&wc);

            let width = 410;
            let height = 148;
            let screen_w = GetSystemMetrics(SM_CXSCREEN).max(width);
            let screen_h = GetSystemMetrics(SM_CYSCREEN).max(height);
            let x = (screen_w - width) / 2;
            let y = (screen_h - height) / 2;

            let title = wide("Local Media Manager");
            let hwnd = CreateWindowExW(
                WS_EX_TOOLWINDOW,
                class_name.as_ptr(),
                title.as_ptr(),
                WS_POPUP | WS_VISIBLE,
                x, y, width, height,
                ptr::null_mut(),
                ptr::null_mut(),
                hinstance,
                ptr::null(),
            );
            if hwnd.is_null() {
                return;
            }
            let rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, 18, 18);
            if !rgn.is_null() {
                SetWindowRgn(hwnd, rgn, 1);
            }
            SPLASH_HWND.store(hwnd as isize, Ordering::SeqCst);
            if SPLASH_CLOSED.load(Ordering::SeqCst) {
                let _ = DestroyWindow(hwnd);
                SPLASH_HWND.store(0, Ordering::SeqCst);
                return;
            }
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            UpdateWindow(hwnd);

            let mut msg: MSG = std::mem::zeroed();
            while GetMessageW(&mut msg, ptr::null_mut(), 0, 0) > 0 {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
            SPLASH_HWND.store(0, Ordering::SeqCst);
            let _ = size_of::<MSG>();
        });
    }

    pub fn close() {
        SPLASH_CLOSED.store(true, Ordering::SeqCst);
        let raw = SPLASH_HWND.swap(0, Ordering::SeqCst);
        if raw != 0 {
            unsafe {
                PostMessageW(raw as HWND, WM_CLOSE, 0, 0);
            }
        }
    }
}

#[cfg(not(windows))]
mod win_splash {
    pub fn show() {}
    pub fn close() {}
}

fn reveal_main_window_and_close_splash(app: &AppHandle) {
    win_splash::close();
    let should_maximize = app
        .try_state::<StartupWindowReveal>()
        .map(|state| {
            let mut guard = state.0.lock().unwrap_or_else(|p| p.into_inner());
            if guard.revealed {
                return None;
            }
            guard.revealed = true;
            Some(guard.pending_maximize)
        })
        .unwrap_or(Some(false));

    let Some(maximize_after_show) = should_maximize else {
        return;
    };
    if let Some(window) = app.get_webview_window("main") {
        let _ = window.show();
        if maximize_after_show {
            let _ = window.maximize();
        }
        let _ = window.set_focus();
    }
}

struct BridgeJobObject {
    #[cfg(windows)]
    raw_handle: Mutex<Option<isize>>,
    #[cfg(not(windows))]
    _marker: (),
}

impl BridgeJobObject {
    fn create() -> Self {
        #[cfg(windows)]
        {
            use windows_sys::Win32::System::JobObjects::{
                CreateJobObjectW, JOBOBJECT_EXTENDED_LIMIT_INFORMATION,
                JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, JobObjectExtendedLimitInformation,
                SetInformationJobObject,
            };
            unsafe {
                let job = CreateJobObjectW(std::ptr::null(), std::ptr::null());
                if job.is_null() {
                    return Self { raw_handle: Mutex::new(None) };
                }
                let mut info: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = std::mem::zeroed();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                let ok = SetInformationJobObject(
                    job,
                    JobObjectExtendedLimitInformation,
                    &info as *const _ as *const _,
                    std::mem::size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
                );
                if ok == 0 {
                    windows_sys::Win32::Foundation::CloseHandle(job);
                    return Self { raw_handle: Mutex::new(None) };
                }
                Self { raw_handle: Mutex::new(Some(job as isize)) }
            }
        }
        #[cfg(not(windows))]
        {
            Self { _marker: () }
        }
    }

    fn assign(&self, child: &Child) {
        #[cfg(windows)]
        {
            use windows_sys::Win32::Foundation::HANDLE;
            use windows_sys::Win32::System::JobObjects::AssignProcessToJobObject;
            let guard = self.raw_handle.lock().unwrap_or_else(|p| p.into_inner());
            if let Some(raw) = *guard {
                unsafe {
                    let _ = AssignProcessToJobObject(raw as HANDLE, child.as_raw_handle() as HANDLE);
                }
            }
        }
        #[cfg(not(windows))]
        let _ = child;
    }
}

impl Drop for BridgeJobObject {
    fn drop(&mut self) {
        #[cfg(windows)]
        {
            use windows_sys::Win32::Foundation::{CloseHandle, HANDLE};
            let mut guard = self.raw_handle.lock().unwrap_or_else(|p| p.into_inner());
            if let Some(raw) = guard.take() {
                unsafe {
                    let _ = CloseHandle(raw as HANDLE);
                }
            }
        }
    }
}

#[derive(Default)]
struct ApprovedDialogPaths {
    read: Mutex<HashSet<String>>,
    write: Mutex<HashSet<String>>,
}

impl ApprovedDialogPaths {
    fn approve_read(&self, path: &Path) {
        self.read.lock().unwrap_or_else(|p| p.into_inner()).insert(normalize_dialog_path_key(path));
    }

    fn approve_write(&self, path: &Path) {
        self.write.lock().unwrap_or_else(|p| p.into_inner()).insert(normalize_dialog_path_key(path));
    }

    fn is_read_approved(&self, path: &Path) -> bool {
        self.read.lock().unwrap_or_else(|p| p.into_inner()).contains(&normalize_dialog_path_key(path))
    }

    fn is_write_approved(&self, path: &Path) -> bool {
        self.write.lock().unwrap_or_else(|p| p.into_inner()).contains(&normalize_dialog_path_key(path))
    }
}

fn normalize_dialog_path_key(path: &Path) -> String {
    let raw = path.to_string_lossy().replace('/', "\\");
    let stripped = raw.strip_prefix("\\\\?\\").unwrap_or(&raw);
    let trimmed = if stripped.len() > 3 {
        stripped.trim_end_matches('\\')
    } else {
        stripped
    };
    if cfg!(windows) {
        trimmed.to_ascii_lowercase()
    } else {
        trimmed.to_string()
    }
}

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ClientRuntimeSettings {
    server_mode: String,
    server_url: String,
    #[serde(default)]
    portable_mode: bool,
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct PersistedClientRuntimeSettings<'a> {
    server_mode: &'a str,
    server_url: &'a str,
}

#[derive(Clone, Debug, Default, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "camelCase")]
struct MainWindowState {
    width: f64,
    height: f64,
    x: Option<f64>,
    y: Option<f64>,
    maximized: bool,
    #[serde(default)]
    physical_x: Option<i32>,
    #[serde(default)]
    physical_y: Option<i32>,
    #[serde(default)]
    scale_factor: Option<f64>,
}

struct MainWindowGeometry(Mutex<Option<MainWindowState>>);

fn window_state_path(app: &AppHandle) -> PathBuf {
    runtime_root(app).join("main-window-state.json")
}

fn read_main_window_state(app: &AppHandle) -> Option<MainWindowState> {
    let bytes = fs::read(window_state_path(app)).ok()?;
    let state: MainWindowState = serde_json::from_slice(&bytes).ok()?;
    if !state.width.is_finite() || !state.height.is_finite() || state.width < 400.0 || state.height < 300.0 {
        return None;
    }
    Some(state)
}

fn persist_main_window_state(app: &AppHandle, state: &MainWindowState) -> Result<(), String> {
    if !state.width.is_finite() || !state.height.is_finite() || state.width < 400.0 || state.height < 300.0 {
        return Ok(());
    }
    let root = runtime_root(app);
    fs::create_dir_all(&root).map_err(|e| e.to_string())?;
    let path = window_state_path(app);
    let tmp = root.join("main-window-state.json.tmp");
    let bytes = serde_json::to_vec_pretty(state).map_err(|e| e.to_string())?;
    fs::write(&tmp, bytes).map_err(|e| e.to_string())?;
    fs::rename(&tmp, &path).map_err(|e| e.to_string())
}

fn compute_default_window_size(work_w: f64, work_h: f64) -> (f64, f64) {
    let safe_w = if work_w.is_finite() && work_w > 0.0 { work_w } else { 1200.0 };
    let safe_h = if work_h.is_finite() && work_h > 0.0 { work_h } else { 760.0 };
    let max_w = (safe_w * 0.94).max(640.0);
    let max_h = (safe_h * 0.92).max(480.0);
    let min_w = 900.0_f64.min(max_w);
    let min_h = 600.0_f64.min(max_h);
    let width = (safe_w * 0.84).clamp(min_w, 1520.0_f64.min(max_w)).round();
    let height = (safe_h * 0.86).clamp(min_h, 940.0_f64.min(max_h)).round();
    (width, height)
}

fn clamp_window_state_to_monitors(
    saved: &MainWindowState,
    monitors: &[(f64, f64, f64, f64)],
) -> MainWindowState {
    if monitors.is_empty() {
        return MainWindowState {
            width: saved.width.max(900.0).round(),
            height: saved.height.max(600.0).round(),
            x: saved.x,
            y: saved.y,
            maximized: saved.maximized,
            physical_x: saved.physical_x,
            physical_y: saved.physical_y,
            scale_factor: saved.scale_factor,
        };
    }

    let target = match (saved.x, saved.y) {
        (Some(sx), Some(sy)) if sx.is_finite() && sy.is_finite() => {
            let cx = sx + saved.width / 2.0;
            let cy = sy + saved.height / 2.0;
            monitors
                .iter()
                .copied()
                .find(|&(mx, my, mw, mh)| cx >= mx && cx <= mx + mw && cy >= my && cy <= my + mh)
                .or_else(|| {
                    monitors
                        .iter()
                        .copied()
                        .max_by(|a, b| {
                            let area = |m: (f64, f64, f64, f64)| -> f64 {
                                let ix = (sx + saved.width).min(m.0 + m.2) - sx.max(m.0);
                                let iy = (sy + saved.height).min(m.1 + m.3) - sy.max(m.1);
                                if ix > 0.0 && iy > 0.0 { ix * iy } else { 0.0 }
                            };
                            area(*a).total_cmp(&area(*b))
                        })
                })
                .unwrap_or(monitors[0])
        }
        _ => monitors[0],
    };

    let (mx, my, mw, mh) = target;
    let max_w = (mw * 0.98).max(640.0);
    let max_h = (mh * 0.98).max(480.0);
    let min_w = 900.0_f64.min(mw * 0.96).max(640.0_f64.min(max_w));
    let min_h = 600.0_f64.min(mh * 0.96).max(480.0_f64.min(max_h));
    let width = saved.width.clamp(min_w, max_w).round();
    let height = saved.height.clamp(min_h, max_h).round();
    let (x, y) = match (saved.x, saved.y) {
        (Some(sx), Some(sy)) if sx.is_finite() && sy.is_finite() => (
            Some(sx.clamp(mx, (mx + mw - width).max(mx)).round()),
            Some(sy.clamp(my, (my + mh - height).max(my)).round()),
        ),
        _ => (None, None),
    };

    MainWindowState {
        width,
        height,
        x,
        y,
        maximized: saved.maximized,
        physical_x: saved.physical_x,
        physical_y: saved.physical_y,
        scale_factor: saved.scale_factor,
    }
}

#[derive(Clone, Copy, Debug)]
struct PhysicalMonitorWorkArea {
    x: i32,
    y: i32,
    width: u32,
    height: u32,
    scale: f64,
}

fn collect_monitor_physical_work_areas(window: &tauri::WebviewWindow) -> Vec<PhysicalMonitorWorkArea> {
    let mut areas = Vec::new();
    let to_physical = |monitor: &tauri::Monitor| -> Option<PhysicalMonitorWorkArea> {
        let scale = monitor.scale_factor();
        if !scale.is_finite() || scale <= 0.0 {
            return None;
        }
        let work = monitor.work_area();
        if work.size.width == 0 || work.size.height == 0 {
            return None;
        }
        Some(PhysicalMonitorWorkArea {
            x: work.position.x,
            y: work.position.y,
            width: work.size.width,
            height: work.size.height,
            scale,
        })
    };
    if let Ok(Some(primary)) = window.primary_monitor() {
        if let Some(area) = to_physical(&primary) {
            areas.push(area);
        }
    }
    if let Ok(available) = window.available_monitors() {
        for monitor in available {
            if let Some(area) = to_physical(&monitor) {
                if !areas.iter().any(|existing| {
                    existing.x == area.x
                        && existing.y == area.y
                        && existing.width == area.width
                        && existing.height == area.height
                }) {
                    areas.push(area);
                }
            }
        }
    }
    areas
}

fn clamp_physical_window_geometry(
    saved: &MainWindowState,
    monitors: &[PhysicalMonitorWorkArea],
) -> Option<(i32, i32, u32, u32)> {
    let (px, py) = (saved.physical_x?, saved.physical_y?);
    if monitors.is_empty() || !saved.width.is_finite() || !saved.height.is_finite() {
        return None;
    }
    let saved_scale = saved
        .scale_factor
        .filter(|s| s.is_finite() && *s > 0.0)
        .unwrap_or(1.0);
    let approx_pw = (saved.width * saved_scale).round().max(400.0);
    let approx_ph = (saved.height * saved_scale).round().max(300.0);
    let cx = px as f64 + approx_pw / 2.0;
    let cy = py as f64 + approx_ph / 2.0;

    let target = monitors
        .iter()
        .copied()
        .find(|m| {
            cx >= m.x as f64
                && cx <= (m.x as f64 + m.width as f64)
                && cy >= m.y as f64
                && cy <= (m.y as f64 + m.height as f64)
        })
        .or_else(|| {
            monitors.iter().copied().max_by(|a, b| {
                let overlap = |m: PhysicalMonitorWorkArea| -> f64 {
                    let ix = (px as f64 + approx_pw).min(m.x as f64 + m.width as f64)
                        - (px as f64).max(m.x as f64);
                    let iy = (py as f64 + approx_ph).min(m.y as f64 + m.height as f64)
                        - (py as f64).max(m.y as f64);
                    if ix > 0.0 && iy > 0.0 { ix * iy } else { 0.0 }
                };
                overlap(*a).total_cmp(&overlap(*b))
            })
        })
        .unwrap_or(monitors[0]);

    let target_w_logical = target.width as f64 / target.scale;
    let target_h_logical = target.height as f64 / target.scale;
    let max_w_logical = (target_w_logical * 0.98).max(640.0);
    let max_h_logical = (target_h_logical * 0.98).max(480.0);
    let min_w_logical = 900.0_f64.min(target_w_logical * 0.96).max(640.0_f64.min(max_w_logical));
    let min_h_logical = 600.0_f64.min(target_h_logical * 0.96).max(480.0_f64.min(max_h_logical));
    let clamped_pw = (saved.width.clamp(min_w_logical, max_w_logical) * target.scale)
        .round()
        .clamp(400.0, target.width as f64) as u32;
    let clamped_ph = (saved.height.clamp(min_h_logical, max_h_logical) * target.scale)
        .round()
        .clamp(300.0, target.height as f64) as u32;
    let max_x = target.x + (target.width.saturating_sub(clamped_pw) as i32);
    let max_y = target.y + (target.height.saturating_sub(clamped_ph) as i32);
    let clamped_x = px.clamp(target.x, max_x.max(target.x));
    let clamped_y = py.clamp(target.y, max_y.max(target.y));
    Some((clamped_x, clamped_y, clamped_pw, clamped_ph))
}

fn collect_monitor_work_areas(window: &tauri::WebviewWindow) -> Vec<(f64, f64, f64, f64)> {
    let mut areas = Vec::new();
    let to_logical = |monitor: &tauri::Monitor| -> Option<(f64, f64, f64, f64)> {
        let scale = monitor.scale_factor();
        if !scale.is_finite() || scale <= 0.0 {
            return None;
        }
        let work = monitor.work_area();
        Some((
            work.position.x as f64 / scale,
            work.position.y as f64 / scale,
            work.size.width as f64 / scale,
            work.size.height as f64 / scale,
        ))
    };
    if let Ok(Some(primary)) = window.primary_monitor() {
        if let Some(area) = to_logical(&primary) {
            areas.push(area);
        }
    }
    if let Ok(available) = window.available_monitors() {
        for monitor in available {
            if let Some(area) = to_logical(&monitor) {
                if !areas.iter().any(|existing| {
                    (existing.0 - area.0).abs() < 1.0
                        && (existing.1 - area.1).abs() < 1.0
                        && (existing.2 - area.2).abs() < 1.0
                        && (existing.3 - area.3).abs() < 1.0
                }) {
                    areas.push(area);
                }
            }
        }
    }
    areas
}

fn flush_main_window_state(app: &AppHandle) {
    if let Some(geometry) = app.try_state::<MainWindowGeometry>() {
        let snapshot = geometry.0.lock().unwrap_or_else(|p| p.into_inner()).clone();
        if let Some(state) = snapshot {
            let _ = persist_main_window_state(app, &state);
        }
    }
}

#[derive(Default)]
struct ExitWatchdogState {
    frontend_ready: bool,
    pending_since: Option<Instant>,
    paused: bool,
    generation: u64,
}

struct ExitWatchdog(Mutex<ExitWatchdogState>);

#[derive(Debug, PartialEq, Eq)]
enum WatchdogDecision {
    ForceImmediate(&'static str),
    Arm(u64),
}

fn watchdog_flags(app: &AppHandle) -> (bool, bool) {
    app.try_state::<ExitWatchdog>()
        .map(|watchdog| {
            let state = watchdog.0.lock().unwrap_or_else(|p| p.into_inner());
            (state.frontend_ready, state.pending_since.is_some())
        })
        .unwrap_or((false, false))
}

fn cancel_watchdog_state(app: &AppHandle) {
    if let Some(watchdog) = app.try_state::<ExitWatchdog>() {
        let mut state = watchdog.0.lock().unwrap_or_else(|p| p.into_inner());
        state.pending_since = None;
        state.paused = false;
        state.generation = state.generation.wrapping_add(1);
    }
}

fn decide_exit_watchdog(state: &mut ExitWatchdogState, now: Instant) -> WatchdogDecision {
    if !state.frontend_ready {
        return WatchdogDecision::ForceImmediate("before_frontend_ready");
    }
    if state
        .pending_since
        .is_some_and(|since| now.saturating_duration_since(since) >= Duration::from_millis(500))
    {
        return WatchdogDecision::ForceImmediate("second_attempt");
    }
    if state.pending_since.is_none() {
        state.pending_since = Some(now);
    }
    state.paused = false;
    state.generation = state.generation.wrapping_add(1);
    WatchdogDecision::Arm(state.generation)
}

fn arm_exit_watchdog(app: &AppHandle, source: &'static str) -> bool {
    let decision = {
        let Some(watchdog) = app.try_state::<ExitWatchdog>() else {
            return false;
        };
        let mut state = watchdog.0.lock().unwrap_or_else(|p| p.into_inner());
        decide_exit_watchdog(&mut state, Instant::now())
    };
    match decision {
        WatchdogDecision::ForceImmediate(reason) => {
            let message = if reason == "before_frontend_ready" {
                format!("force_exit_before_frontend_ready source={source}")
            } else {
                format!("force_exit_second_attempt source={source}")
            };
            append_desktop_log(app, &message);
            flush_main_window_state(app);
            app.exit(0);
            true
        }
        WatchdogDecision::Arm(expected_generation) => {
            let handle = app.clone();
            thread::spawn(move || {
                thread::sleep(Duration::from_secs(4));
                let should_exit = handle
                    .try_state::<ExitWatchdog>()
                    .map(|watchdog| {
                        let state = watchdog.0.lock().unwrap_or_else(|p| p.into_inner());
                        state.generation == expected_generation
                            && state.pending_since.is_some()
                            && !state.paused
                    })
                    .unwrap_or(false);
                if should_exit {
                    append_desktop_log(
                        &handle,
                        &format!("watchdog_forced_exit source={source} timeout_secs=4"),
                    );
                    flush_main_window_state(&handle);
                    handle.exit(0);
                }
            });
            false
        }
    }
}

fn restore_and_track_main_window(app: &tauri::App, test_mode: bool) {
    let Some(window) = app.get_webview_window("main") else {
        return;
    };
    let monitors = collect_monitor_work_areas(&window);
    let physical_monitors = collect_monitor_physical_work_areas(&window);
    let initial_state = if let Some(saved) = read_main_window_state(app.handle()) {
        let clamped = clamp_window_state_to_monitors(&saved, &monitors);
        if let Some((px, py, pw, ph)) = clamp_physical_window_geometry(&saved, &physical_monitors) {
            // Place on the target monitor in physical coordinates first so Windows applies
            // that monitor's DPI before applying size, preventing mixed-DPI WebView2 offset.
            let _ = window.set_position(tauri::PhysicalPosition::new(px, py));
            let _ = window.set_size(tauri::PhysicalSize::new(pw, ph));
        } else {
            let _ = window.set_size(tauri::LogicalSize::new(clamped.width, clamped.height));
            match (clamped.x, clamped.y) {
                (Some(x), Some(y)) => {
                    let _ = window.set_position(tauri::LogicalPosition::new(x, y));
                }
                _ => {
                    let _ = window.center();
                }
            }
        }
        if clamped.maximized && !test_mode {
            if let Some(reveal) = app.try_state::<StartupWindowReveal>() {
                reveal.0.lock().unwrap_or_else(|p| p.into_inner()).pending_maximize = true;
            } else {
                let _ = window.maximize();
            }
        }
        Some(clamped)
    } else if let Some(&(_, _, work_w, work_h)) = monitors.first() {
        let (width, height) = compute_default_window_size(work_w, work_h);
        let _ = window.set_size(tauri::LogicalSize::new(width, height));
        let _ = window.center();
        Some(MainWindowState {
            width,
            height,
            x: None,
            y: None,
            maximized: false,
            physical_x: None,
            physical_y: None,
            scale_factor: None,
        })
    } else {
        None
    };

    if let Some(geometry) = app.try_state::<MainWindowGeometry>() {
        *geometry.0.lock().unwrap_or_else(|p| p.into_inner()) = initial_state;
    }

    let app_handle = app.handle().clone();
    let tracked_window = window.clone();
    let last_monitor_key: Mutex<Option<(i32, i32)>> = Mutex::new(
        window
            .current_monitor()
            .ok()
            .flatten()
            .map(|m| (m.position().x, m.position().y)),
    );
    window.on_window_event(move |event| match event {
        tauri::WindowEvent::ScaleFactorChanged { .. } => {
            if !tracked_window.is_minimized().unwrap_or(false) {
                if let Ok(size) = tracked_window.inner_size() {
                    if size.width > 0 && size.height > 0 && !tracked_window.is_maximized().unwrap_or(false) {
                        let _ = tracked_window.set_size(size);
                    }
                }
                let _ = tracked_window.eval("window.dispatchEvent(new Event('resize'));");
            }
        }
        tauri::WindowEvent::Resized(_) | tauri::WindowEvent::Moved(_) => {
            if tracked_window.is_minimized().unwrap_or(false) {
                return;
            }
            if matches!(event, tauri::WindowEvent::Moved(_)) {
                if let Ok(Some(cur_monitor)) = tracked_window.current_monitor() {
                    let key = (cur_monitor.position().x, cur_monitor.position().y);
                    let mut prev = last_monitor_key.lock().unwrap_or_else(|p| p.into_inner());
                    if prev.as_ref() != Some(&key) {
                        *prev = Some(key);
                        // Re-sync layout & WebView2 viewport metrics whenever the window lands on another monitor.
                        let _ = tracked_window.eval("window.dispatchEvent(new Event('resize'));");
                    }
                }
            }
            let maximized = tracked_window.is_maximized().unwrap_or(false);
            let scale = tracked_window.scale_factor().unwrap_or(1.0);
            if !scale.is_finite() || scale <= 0.0 {
                return;
            }
            if let Some(geometry) = app_handle.try_state::<MainWindowGeometry>() {
                let mut guard = geometry.0.lock().unwrap_or_else(|p| p.into_inner());
                if maximized {
                    if let Some(state) = guard.as_mut() {
                        state.maximized = true;
                        state.scale_factor = Some(scale);
                        if let Ok(Some(cur_monitor)) = tracked_window.current_monitor() {
                            let work = cur_monitor.work_area();
                            state.physical_x = Some(work.position.x);
                            state.physical_y = Some(work.position.y);
                        }
                    }
                    return;
                }
                if let Ok(size) = tracked_window.inner_size() {
                    let width = (size.width as f64 / scale).round();
                    let height = (size.height as f64 / scale).round();
                    if width >= 400.0 && height >= 300.0 {
                        let (x, y, physical_x, physical_y) = match tracked_window.outer_position() {
                            Ok(pos) => (
                                Some((pos.x as f64 / scale).round()),
                                Some((pos.y as f64 / scale).round()),
                                Some(pos.x),
                                Some(pos.y),
                            ),
                            Err(_) => (
                                guard.as_ref().and_then(|s| s.x),
                                guard.as_ref().and_then(|s| s.y),
                                guard.as_ref().and_then(|s| s.physical_x),
                                guard.as_ref().and_then(|s| s.physical_y),
                            ),
                        };
                        *guard = Some(MainWindowState {
                            width,
                            height,
                            x,
                            y,
                            maximized: false,
                            physical_x,
                            physical_y,
                            scale_factor: Some(scale),
                        });
                    }
                }
            }
        }
        tauri::WindowEvent::CloseRequested { .. } => {
            flush_main_window_state(&app_handle);
            let (frontend_ready, pending) = watchdog_flags(&app_handle);
            append_desktop_log(
                &app_handle,
                &format!(
                    "window_close_requested frontend_ready={frontend_ready} pending={pending}"
                ),
            );
            let _ = arm_exit_watchdog(&app_handle, "window_close");
        }
        tauri::WindowEvent::Destroyed => {
            flush_main_window_state(&app_handle);
        }
        _ => {}
    });
}

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ClientPlaybackSettings {
    player_path: String,
    use_system_default: bool,
}

impl Default for ClientPlaybackSettings {
    fn default() -> Self {
        Self { player_path: String::new(), use_system_default: true }
    }
}

impl Default for ClientRuntimeSettings {
    fn default() -> Self {
        Self {
            server_mode: "Local".into(),
            server_url: "http://127.0.0.1:47831".into(),
            portable_mode: is_portable_mode(),
        }
    }
}

const PORTABLE_DATA_DIR_NAME: &str = "portable-data";

fn detect_portable_root_from_exe(exe_path: Option<&Path>, env_portable: bool) -> Option<PathBuf> {
    let exe_dir = exe_path?.parent()?;
    if env_portable
        || exe_dir.join("portable.flag").is_file()
        || exe_dir.join("portable.txt").is_file()
    {
        return Some(exe_dir.to_path_buf());
    }
    None
}

fn portable_root() -> Option<PathBuf> {
    let exe_path = std::env::current_exe().ok();
    let env_portable = std::env::var("LMM_PORTABLE_MODE").ok().as_deref() == Some("1");
    detect_portable_root_from_exe(exe_path.as_deref(), env_portable)
}

fn is_portable_mode() -> bool {
    portable_root().is_some()
}

fn portable_data_base() -> Option<PathBuf> {
    portable_root().map(|dir| dir.join(PORTABLE_DATA_DIR_NAME))
}

fn portable_webview_data_dir() -> Option<PathBuf> {
    portable_data_base().map(|base| base.join("webview2"))
}

fn portable_cache_dir() -> Option<PathBuf> {
    portable_data_base().map(|base| base.join("cache"))
}

fn is_protected_windows_directory_with_roots(path: &Path, protected_roots: &[&str]) -> bool {
    let normalized = normalize_dialog_path_key(path);
    protected_roots.iter().any(|root| {
        let root_norm = normalize_dialog_path_key(Path::new(root));
        if root_norm.is_empty() {
            return false;
        }
        normalized == root_norm
            || normalized
                .strip_prefix(&root_norm)
                .is_some_and(|rest| rest.starts_with('\\'))
    })
}

fn is_protected_windows_directory(path: &Path) -> bool {
    #[cfg(windows)]
    {
        let mut owned = Vec::<String>::new();
        for key in ["ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "SystemRoot"] {
            if let Ok(val) = std::env::var(key) {
                let trimmed = val.trim();
                if !trimmed.is_empty() {
                    owned.push(trimmed.to_string());
                }
            }
        }
        owned.push("C:\\Program Files".to_string());
        owned.push("C:\\Program Files (x86)".to_string());
        owned.push("C:\\Windows".to_string());
        let refs: Vec<&str> = owned.iter().map(|s| s.as_str()).collect();
        is_protected_windows_directory_with_roots(path, &refs)
    }
    #[cfg(not(windows))]
    {
        let _ = path;
        false
    }
}

fn validate_portable_root_writable(portable_dir: &Path) -> Result<PathBuf, String> {
    if is_protected_windows_directory(portable_dir) {
        return Err(format!(
            "便携版位于受系统保护的目录（{}），无法就地保存便携数据。\n\n请将整个便携版文件夹移动或解压到非系统保护目录（例如 D:\\工具\\LocalMediaManager 或移动硬盘）后再启动。",
            portable_dir.display()
        ));
    }
    let data_dir = portable_dir.join(PORTABLE_DATA_DIR_NAME);
    fs::create_dir_all(&data_dir).map_err(|error| {
        format!(
            "便携版目录不可写（{}）：{error}\n\n请将整个便携版文件夹移动或解压到可写目录后再启动。",
            portable_dir.display()
        )
    })?;
    let probe = data_dir.join(format!(".lmm-portable-probe-{}.tmp", Uuid::new_v4().simple()));
    fs::write(&probe, b"ok").map_err(|error| {
        format!(
            "便携版目录缺少写入权限（{}）：{error}\n\n请将整个便携版文件夹移动到可写磁盘或移动硬盘后再启动。",
            portable_dir.display()
        )
    })?;
    let _ = fs::remove_file(&probe);
    Ok(data_dir)
}

fn runtime_root(app: &AppHandle) -> PathBuf {
    if let Some(value) = std::env::var_os("LMM_RUNTIME_ROOT") {
        let path = PathBuf::from(value);
        if !path.as_os_str().is_empty() {
            return path;
        }
    }
    if let Some(base) = portable_data_base() {
        return base.join("runtime");
    }
    app.path()
        .app_config_dir()
        .unwrap_or_else(|_| PathBuf::from("runtime"))
        .join("runtime")
}

fn summarize_server_url(value: &str) -> String {
    let trimmed = value.trim();
    let without_scheme = trimmed.split_once("://").map(|(_, rest)| rest).unwrap_or(trimmed);
    let authority = without_scheme
        .split(|c| c == '/' || c == '?' || c == '#')
        .next()
        .unwrap_or("");
    let host = authority.rsplit_once('@').map(|(_, value)| value).unwrap_or(authority);
    if host.is_empty() {
        "<redacted>".to_string()
    } else {
        host.to_string()
    }
}

fn read_runtime(app: &AppHandle) -> ClientRuntimeSettings {
    let portable = is_portable_mode();
    if let Some(env_url) = std::env::var("LMM_REMOTE_SERVER_URL").ok().map(|v| v.trim().trim_end_matches('/').to_string()).filter(|v| !v.is_empty()) {
        return ClientRuntimeSettings {
            server_mode: "Remote".into(),
            server_url: env_url,
            portable_mode: portable,
        };
    }
    let path = runtime_root(app).join("client-runtime.json");
    let Ok(bytes) = fs::read(&path) else { return ClientRuntimeSettings::default() };
    let mut parsed: ClientRuntimeSettings = serde_json::from_slice(&bytes).unwrap_or_default();
    parsed.portable_mode = portable;
    parsed
}

fn remote_secrets_path(app: &AppHandle) -> PathBuf {
    runtime_root(app).join("remote-device-secrets.dpapi")
}

fn clear_remote_auth_secrets(app: &AppHandle) -> Result<(), String> {
    let path = remote_secrets_path(app);
    match fs::remove_file(path) {
        Ok(()) => Ok(()),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(()),
        Err(error) => Err(error.to_string()),
    }
}

#[tauri::command]
fn get_client_runtime(app: AppHandle) -> ClientRuntimeSettings {
    read_runtime(&app)
}

fn persist_runtime(app: &AppHandle, value: &ClientRuntimeSettings) -> Result<(), String> {
    let root = runtime_root(app);
    fs::create_dir_all(&root).map_err(|e| e.to_string())?;
    let path = root.join("client-runtime.json");
    let tmp = root.join("client-runtime.json.tmp");
    let persisted = PersistedClientRuntimeSettings {
        server_mode: &value.server_mode,
        server_url: &value.server_url,
    };
    let bytes = serde_json::to_vec_pretty(&persisted).map_err(|e| e.to_string())?;
    fs::write(&tmp, bytes).map_err(|e| e.to_string())?;
    fs::rename(&tmp, &path).map_err(|e| e.to_string())
}

fn normalized_runtime(settings: ClientRuntimeSettings) -> Result<ClientRuntimeSettings, String> {
    let mode = if settings.server_mode.eq_ignore_ascii_case("Remote") { "Remote" } else { "Local" };
    let url = settings.server_url.trim().trim_end_matches('/').to_string();
    if mode == "Remote" && !(url.starts_with("http://") || url.starts_with("https://")) {
        return Err("Remote Server URL 必须使用 http 或 https。".into());
    }
    Ok(ClientRuntimeSettings {
        server_mode: mode.into(),
        server_url: if mode == "Local" { "http://127.0.0.1:47831".into() } else { url },
        portable_mode: is_portable_mode(),
    })
}

fn data_root(app: &AppHandle) -> Result<PathBuf, String> {
    if let Some(value) = std::env::var_os("LMM_DATA_ROOT") {
        let value = PathBuf::from(value);
        if !value.as_os_str().is_empty() {
            return Ok(value);
        }
    }
    if let Some(base) = portable_data_base() {
        return Ok(base);
    }
    app.path()
        .app_local_data_dir()
        .map(|path| path.join("数据"))
        .map_err(|error| format!("无法确定本地数据目录：{error}"))
}

fn ensure_data_root(root: &Path) -> Result<(), String> {
    for child in ["data", "config", "logs", "MediaStorage", "cache"] {
        fs::create_dir_all(root.join(child))
            .map_err(|error| format!("无法创建本地数据目录 {}：{error}", root.join(child).display()))?;
    }
    Ok(())
}

fn log_root(app: &AppHandle) -> PathBuf {
    if let Some(value) = std::env::var_os("LMM_LOG_ROOT") {
        let path = PathBuf::from(value);
        if !path.as_os_str().is_empty() {
            return path;
        }
    }
    if let Some(base) = portable_data_base() {
        return base.join("logs");
    }
    app.path()
        .app_local_data_dir()
        .map(|path| path.join("logs"))
        .unwrap_or_else(|_| PathBuf::from("logs"))
}

fn migration_args_for_data_root(root: &Path) -> &'static [&'static str] {
    let db = root.join("data").join("LocalMediaManager.db");
    let has_existing_db = db.is_file()
        && fs::metadata(&db).map(|meta| meta.len() > 0).unwrap_or(false);
    if has_existing_db {
        &["upgrade", "--confirm", "--skip-backup-when-up-to-date"]
    } else {
        &["init"]
    }
}

fn bridge_migration_args(root: &Path) -> Vec<&'static str> {
    let mut args = vec!["--migration"];
    args.extend_from_slice(migration_args_for_data_root(root));
    args
}

fn run_local_migration(app: &AppHandle, root: &Path) -> Result<(), String> {
    let args = migration_args_for_data_root(root);
    let is_init = args == ["init"];
    let explicit_migration = std::env::var_os("LMM_MIGRATION_PATH")
        .map(PathBuf::from)
        .filter(|path| path.is_file());
    let mut command = if let Some(path) = explicit_migration {
        let mut cmd = Command::new(path);
        cmd.args(args);
        cmd
    } else if let Some(bridge_path) = bridge_candidates_from(app).into_iter().find(|path| path.is_file()) {
        let mut cmd = Command::new(bridge_path);
        cmd.args(bridge_migration_args(root));
        cmd
    } else if let Some(mig_path) = migration_candidates_from(app).into_iter().find(|path| path.is_file()) {
        let mut cmd = Command::new(mig_path);
        cmd.args(args);
        cmd
    } else {
        if is_init {
            return Err("数据库初始化失败：未找到 LocalMediaManager.Bridge.exe。".into());
        }
        return Ok(());
    };
    command.env("LMM_NEXT_DATA_ROOT", root);
    command.env("LMM_DATA_ROOT", root);
    command.env("LMM_LEGACY_ROOT", root);
    if is_portable_mode() {
        let media_storage = root.join("MediaStorage");
        let cache_dir = root.join("cache");
        let _ = fs::create_dir_all(&media_storage);
        let _ = fs::create_dir_all(&cache_dir);
        command.env("LMM_PORTABLE_MODE", "1");
        command.env("LMM_IMAGE_ROOT", &media_storage);
        command.env("TEMP", &cache_dir);
        command.env("TMP", &cache_dir);
    }
    let label = if is_init { "数据库初始化" } else { "数据库升级" };
    configure_release_process(&mut command, &log_root(app).join("migration.log"))
        .map_err(|error| format!("{label}日志初始化失败：{error}"))?;
    let status = command.status().map_err(|error| format!("{label}启动失败：{error}"))?;
    if !status.success() {
        return Err(format!("{label}失败：{status}"));
    }
    Ok(())
}

fn has_explicit_migration_binary() -> bool {
    std::env::var_os("LMM_MIGRATION_PATH")
        .map(PathBuf::from)
        .map(|path| path.is_file())
        .unwrap_or(false)
}

fn spawn_local_bridge_with_token(
    app: &AppHandle,
    root: &Path,
    token: &str,
    auto_migrate: bool,
) -> Result<Child, String> {
    let path = bridge_candidates_from(app)
        .into_iter()
        .find(|path| path.is_file())
        .ok_or_else(|| "Bridge 启动失败：未找到 Bridge 程序。".to_string())?;
    let mut command = Command::new(path);
    command.env("LMM_BRIDGE_TOKEN", token);
    command.env("LMM_NEXT_DATA_ROOT", root);
    command.env("LMM_DATA_ROOT", root);
    command.env("LMM_LEGACY_ROOT", root);
    if auto_migrate {
        command.env("LMM_AUTO_MIGRATE", "1");
    }
    if is_portable_mode() {
        let media_storage = root.join("MediaStorage");
        let cache_dir = root.join("cache");
        let _ = fs::create_dir_all(&media_storage);
        let _ = fs::create_dir_all(&cache_dir);
        command.env("LMM_PORTABLE_MODE", "1");
        command.env("LMM_IMAGE_ROOT", &media_storage);
        command.env("TEMP", &cache_dir);
        command.env("TMP", &cache_dir);
    }
    let log_path = log_root(app).join("bridge.log");
    let use_rotating_log = !cfg!(debug_assertions);
    if use_rotating_log {
        if let Some(parent) = log_path.parent() {
            fs::create_dir_all(parent)
                .map_err(|error| format!("Bridge 日志初始化失败：{error}"))?;
        }
        command.stdout(Stdio::piped()).stderr(Stdio::piped());
        #[cfg(windows)]
        command.creation_flags(0x0800_0000);
    }
    let mut child = command.spawn().map_err(|error| format!("Bridge 启动失败：{error}"))?;
    if use_rotating_log {
        attach_rotating_process_logs(&mut child, log_path, MAX_LOG_BYTES);
    }
    Ok(child)
}

#[allow(dead_code)]
fn spawn_local_bridge(app: &AppHandle, root: &Path) -> Result<(Child, String), String> {
    let token = Uuid::new_v4().simple().to_string();
    let child = spawn_local_bridge_with_token(app, root, &token, false)?;
    Ok((child, token))
}

fn wait_for_local_bridge(process: &BridgeProcess, timeout: Duration) -> Result<(), String> {
    let deadline = Instant::now() + timeout;
    loop {
        if bridge_port_state() == BridgePortState::LocalMediaManager {
            return Ok(());
        }
        let mut guard = process.0.lock().unwrap_or_else(|poison| poison.into_inner());
        if let Some(child) = guard.as_mut() {
            if let Ok(Some(status)) = child.try_wait() {
                *guard = None;
                return Err(format!("Bridge 启动后退出：{status}"));
            }
        } else {
            return Err("本地 Bridge 未运行。".into());
        }
        drop(guard);
        if Instant::now() >= deadline {
            return Err("等待本地 Bridge 健康超时，请查看 bridge.log。".into());
        }
        thread::sleep(Duration::from_millis(100));
    }
}

fn request_bridge_graceful_shutdown(session_token: &str) {
    if session_token.is_empty() {
        return;
    }
    let address = SocketAddr::from(([127, 0, 0, 1], 47831));
    let Ok(mut stream) = TcpStream::connect_timeout(&address, Duration::from_millis(250)) else {
        return;
    };
    let _ = stream.set_read_timeout(Some(Duration::from_millis(400)));
    let _ = stream.set_write_timeout(Some(Duration::from_millis(400)));
    let req = format!(
        "POST /api/system/shutdown HTTP/1.1\r\nHost: 127.0.0.1:47831\r\nX-LMM-Session: {session_token}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
    );
    let _ = stream.write_all(req.as_bytes());
    let mut discard = [0u8; 256];
    let _ = stream.read(&mut discard);
}

fn stop_managed_bridge(process: &BridgeProcess, token: Option<&BridgeSessionToken>) {
    let session_token = token
        .map(|t| {
            let mut guard = t.0.lock().unwrap_or_else(|poison| poison.into_inner());
            std::mem::take(&mut *guard)
        })
        .unwrap_or_default();
    let child_opt = process.0.lock().unwrap_or_else(|poison| poison.into_inner()).take();
    let Some(mut child) = child_opt else {
        return;
    };
    if !session_token.is_empty() {
        request_bridge_graceful_shutdown(&session_token);
        let deadline = Instant::now() + Duration::from_millis(2500);
        while Instant::now() < deadline {
            match child.try_wait() {
                Ok(Some(_)) => return,
                Ok(None) => thread::sleep(Duration::from_millis(50)),
                Err(_) => break,
            }
        }
    }
    let _ = child.kill();
    let _ = child.wait();
}

#[tauri::command]
async fn save_client_runtime(app: AppHandle, settings: ClientRuntimeSettings) -> Result<ClientRuntimeSettings, String> {
    tauri::async_runtime::spawn_blocking(move || {
        let value = normalized_runtime(settings)?;
        let lifecycle = app.state::<BridgeLifecycle>();
        let process = app.state::<BridgeProcess>();
        let token = app.state::<BridgeSessionToken>();
        let job = app.state::<BridgeJobObject>();
        let _transition = lifecycle.0.lock().unwrap_or_else(|poison| poison.into_inner());
        let current = read_runtime(&app);
        let mut started_here = false;
        if value.server_mode == "Local" {
            let root = data_root(&app)?;
            ensure_data_root(&root)?;
            let managed_running = {
                let mut guard = process.0.lock().unwrap_or_else(|poison| poison.into_inner());
                if let Some(child) = guard.as_mut() {
                    match child.try_wait() {
                        Ok(None) => true,
                        Ok(Some(_)) | Err(_) => {
                            *guard = None;
                            false
                        }
                    }
                } else {
                    false
                }
            };
            if !managed_running {
                match bridge_port_state() {
                    BridgePortState::LocalMediaManager => {
                        return Err("检测到其他 Local Media Manager Bridge 正在使用端口 47831，请先关闭它。".into());
                    }
                    BridgePortState::UnknownService => {
                        return Err("端口 47831 已被其他程序占用，无法安全切回本机服务。".into());
                    }
                    BridgePortState::Available => {
                        let new_token = Uuid::new_v4().simple().to_string();
                        let explicit_mig = has_explicit_migration_binary();
                        if explicit_mig {
                            run_local_migration(&app, &root)?;
                        }
                        let child = spawn_local_bridge_with_token(&app, &root, &new_token, !explicit_mig)?;
                        job.assign(&child);
                        *process.0.lock().unwrap_or_else(|poison| poison.into_inner()) = Some(child);
                        *token.0.lock().unwrap_or_else(|poison| poison.into_inner()) = new_token;
                        started_here = true;
                    }
                }
            }
            if let Err(error) = wait_for_local_bridge(&process, Duration::from_secs(25)) {
                if started_here {
                    stop_managed_bridge(&process, Some(&token));
                }
                return Err(error);
            }
        }
        if let Err(error) = persist_runtime(&app, &value) {
            if started_here {
                stop_managed_bridge(&process, Some(&token));
            }
            return Err(format!("保存运行时配置失败：{error}"));
        }
        if value.server_mode == "Remote" && current.server_mode.eq_ignore_ascii_case("Local") {
            stop_managed_bridge(&process, Some(&token));
        }
        Ok(value)
    })
    .await
    .map_err(|error| format!("运行时切换任务异常：{error}"))?
}

fn playback_settings_path(app: &AppHandle) -> PathBuf {
    runtime_root(app).join("client-playback.json")
}

#[tauri::command]
fn get_client_playback(app: AppHandle) -> ClientPlaybackSettings {
    fs::read(playback_settings_path(&app))
        .ok()
        .and_then(|bytes| serde_json::from_slice(&bytes).ok())
        .unwrap_or_default()
}

#[tauri::command]
fn save_client_playback(app: AppHandle, settings: ClientPlaybackSettings) -> Result<ClientPlaybackSettings, String> {
    let value = ClientPlaybackSettings {
        player_path: settings.player_path.trim().to_string(),
        use_system_default: settings.use_system_default,
    };
    let root = runtime_root(&app);
    fs::create_dir_all(&root).map_err(|e| e.to_string())?;
    let path = playback_settings_path(&app);
    let tmp = root.join("client-playback.json.tmp");
    fs::write(&tmp, serde_json::to_vec_pretty(&value).map_err(|e| e.to_string())?).map_err(|e| e.to_string())?;
    fs::rename(&tmp, &path).map_err(|e| e.to_string())?;
    Ok(value)
}

#[tauri::command]
fn bridge_session_token(token: tauri::State<'_, BridgeSessionToken>) -> String {
    token.0.lock().unwrap_or_else(|poison| poison.into_inner()).clone()
}

#[tauri::command]
fn mark_frontend_ready(app: AppHandle) {
    if let Some(watchdog) = app.try_state::<ExitWatchdog>() {
        let mut state = watchdog.0.lock().unwrap_or_else(|poison| poison.into_inner());
        state.frontend_ready = true;
    }
    reveal_main_window_and_close_splash(&app);
    append_desktop_log(&app, "frontend_ready");
}

#[tauri::command]
fn pause_exit_watchdog(app: AppHandle) {
    if let Some(watchdog) = app.try_state::<ExitWatchdog>() {
        let mut state = watchdog.0.lock().unwrap_or_else(|poison| poison.into_inner());
        state.paused = true;
        state.pending_since = None;
        state.generation = state.generation.wrapping_add(1);
    }
}

#[tauri::command]
fn cancel_exit_watchdog(app: AppHandle) {
    cancel_watchdog_state(&app);
}

#[tauri::command]
fn close_local_media_manager(app: AppHandle) {
    append_desktop_log(&app, "close_command_received");
    cancel_watchdog_state(&app);
    flush_main_window_state(&app);
    app.exit(0);
}

#[tauri::command]
fn hide_main_window(app: AppHandle) -> Result<(), String> {
    append_desktop_log(&app, "hide_main_window");
    cancel_watchdog_state(&app);
    if let Some(window) = app.get_webview_window("main") {
        window.hide().map_err(|error| error.to_string())?;
    }
    Ok(())
}

#[tauri::command]
fn show_main_window(app: AppHandle) -> Result<(), String> {
    reveal_main_window_and_close_splash(&app);
    if let Some(window) = app.get_webview_window("main") {
        window.show().map_err(|error| error.to_string())?;
        window.unminimize().map_err(|error| error.to_string())?;
        window.set_focus().map_err(|error| error.to_string())?;
    }
    Ok(())
}

#[cfg(windows)]
mod win_dialogs {
    use std::{ffi::c_void, mem::size_of, path::Path, ptr};
    use windows_sys::{
        Win32::{
            Foundation::HWND,
            System::Com::{
                CLSCTX_INPROC_SERVER, COINIT_APARTMENTTHREADED, COINIT_DISABLE_OLE1DDE,
                CoCreateInstance, CoInitializeEx, CoTaskMemFree, CoUninitialize,
            },
            UI::Controls::Dialogs::{
                CommDlgExtendedError, GetOpenFileNameW, GetSaveFileNameW, OFN_EXPLORER,
                OFN_FILEMUSTEXIST, OFN_NOCHANGEDIR, OFN_OVERWRITEPROMPT, OFN_PATHMUSTEXIST,
                OPENFILENAMEW,
            },
        },
        core::GUID,
    };

    const CLSID_FILE_OPEN_DIALOG: GUID = GUID {
        data1: 0xDC1C5A9C,
        data2: 0xE88A,
        data3: 0x4DDE,
        data4: [0xA5, 0xA1, 0x60, 0xF8, 0x2A, 0x20, 0xAE, 0xF7],
    };
    const IID_IFILE_OPEN_DIALOG: GUID = GUID {
        data1: 0xD57C7288,
        data2: 0xD4AD,
        data3: 0x4768,
        data4: [0xBE, 0x02, 0x9D, 0x96, 0x95, 0x32, 0xD9, 0x60],
    };
    const FOS_NOCHANGEDIR: u32 = 0x0000_0008;
    const FOS_PICKFOLDERS: u32 = 0x0000_0020;
    const FOS_FORCEFILESYSTEM: u32 = 0x0000_0040;
    const SIGDN_FILESYSPATH: u32 = 0x8005_8000;
    const HRESULT_CANCELLED: i32 = 0x8007_04C7_u32 as i32;

    struct ComGuard(bool);
    impl Drop for ComGuard {
        fn drop(&mut self) {
            if self.0 {
                unsafe { CoUninitialize() };
            }
        }
    }

    pub fn to_wide_nul(text: &str) -> Vec<u16> {
        text.encode_utf16().chain(std::iter::once(0)).collect()
    }

    pub fn build_filter_wide(pairs: &[(&str, &str)]) -> Vec<u16> {
        let mut out = Vec::new();
        for (label, pattern) in pairs {
            out.extend(label.encode_utf16());
            out.push(0);
            out.extend(pattern.encode_utf16());
            out.push(0);
        }
        out.push(0);
        out
    }

    pub fn pick_folder() -> Result<Option<String>, String> {
        unsafe {
            let init_hr = CoInitializeEx(ptr::null(), (COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE) as u32);
            // S_OK (0) or S_FALSE (1) mean COM is initialized and must be balanced with CoUninitialize.
            // RPC_E_CHANGED_MODE (0x80010106) means COM is already initialized on this thread.
            let should_uninit = init_hr >= 0;
            if init_hr < 0 && init_hr != 0x8001_0106_u32 as i32 {
                return Err(format!("文件夹选择器 COM 初始化失败：0x{:08X}", init_hr as u32));
            }
            let _com_guard = ComGuard(should_uninit);

            let mut dialog_ptr: *mut c_void = ptr::null_mut();
            let hr = CoCreateInstance(
                &CLSID_FILE_OPEN_DIALOG,
                ptr::null_mut(),
                CLSCTX_INPROC_SERVER,
                &IID_IFILE_OPEN_DIALOG,
                &mut dialog_ptr,
            );
            if hr < 0 || dialog_ptr.is_null() {
                return Err(format!("文件夹选择器创建失败：0x{:08X}", hr as u32));
            }

            let vtbl = *(dialog_ptr as *const *const *const c_void);
            let release: unsafe extern "system" fn(*mut c_void) -> u32 = std::mem::transmute(*vtbl.add(2));
            let show: unsafe extern "system" fn(*mut c_void, HWND) -> i32 = std::mem::transmute(*vtbl.add(3));
            let set_options: unsafe extern "system" fn(*mut c_void, u32) -> i32 = std::mem::transmute(*vtbl.add(9));
            let get_options: unsafe extern "system" fn(*mut c_void, *mut u32) -> i32 = std::mem::transmute(*vtbl.add(10));
            let get_result: unsafe extern "system" fn(*mut c_void, *mut *mut c_void) -> i32 = std::mem::transmute(*vtbl.add(20));

            let mut options = 0u32;
            let _ = get_options(dialog_ptr, &mut options);
            let _ = set_options(dialog_ptr, options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR);

            let show_hr = show(dialog_ptr, ptr::null_mut());
            if show_hr == HRESULT_CANCELLED {
                release(dialog_ptr);
                return Ok(None);
            }
            if show_hr < 0 {
                release(dialog_ptr);
                return Err(format!("文件夹选择器打开失败：0x{:08X}", show_hr as u32));
            }

            let mut item_ptr: *mut c_void = ptr::null_mut();
            let res_hr = get_result(dialog_ptr, &mut item_ptr);
            release(dialog_ptr);
            if res_hr < 0 || item_ptr.is_null() {
                return Err(format!("读取所选文件夹失败：0x{:08X}", res_hr as u32));
            }

            let item_vtbl = *(item_ptr as *const *const *const c_void);
            let item_release: unsafe extern "system" fn(*mut c_void) -> u32 = std::mem::transmute(*item_vtbl.add(2));
            let get_display_name: unsafe extern "system" fn(*mut c_void, u32, *mut *mut u16) -> i32 =
                std::mem::transmute(*item_vtbl.add(5));

            let mut path_ptr: *mut u16 = ptr::null_mut();
            let name_hr = get_display_name(item_ptr, SIGDN_FILESYSPATH, &mut path_ptr);
            item_release(item_ptr);
            if name_hr < 0 || path_ptr.is_null() {
                return Err(format!("解析文件夹路径失败：0x{:08X}", name_hr as u32));
            }

            let mut len = 0usize;
            while *path_ptr.add(len) != 0 {
                len += 1;
            }
            let selected = String::from_utf16_lossy(std::slice::from_raw_parts(path_ptr, len));
            CoTaskMemFree(path_ptr.cast());
            Ok((!selected.trim().is_empty()).then_some(selected))
        }
    }

    pub fn pick_open_file(filters: &[(&str, &str)], default_directory: Option<&str>) -> Result<Option<String>, String> {
        let filter_wide = build_filter_wide(filters);
        let init_dir_wide = default_directory
            .map(str::trim)
            .filter(|dir| !dir.is_empty() && Path::new(dir).is_dir())
            .map(to_wide_nul);
        let mut buffer = vec![0u16; 32768];
        let mut ofn: OPENFILENAMEW = unsafe { std::mem::zeroed() };
        ofn.lStructSize = size_of::<OPENFILENAMEW>() as u32;
        ofn.lpstrFilter = filter_wide.as_ptr();
        ofn.nFilterIndex = 1;
        ofn.lpstrFile = buffer.as_mut_ptr();
        ofn.nMaxFile = buffer.len() as u32;
        ofn.lpstrInitialDir = init_dir_wide.as_ref().map_or(ptr::null(), |v| v.as_ptr());
        ofn.Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;

        let ok = unsafe { GetOpenFileNameW(&mut ofn) };
        if ok == 0 {
            let err = unsafe { CommDlgExtendedError() };
            if err == 0 {
                return Ok(None);
            }
            return Err(format!("文件选择器打开失败：0x{err:08X}"));
        }
        let end = buffer.iter().position(|&c| c == 0).unwrap_or(buffer.len());
        let selected = String::from_utf16_lossy(&buffer[..end]).trim().to_string();
        Ok((!selected.is_empty()).then_some(selected))
    }

    pub fn pick_save_file(suggested_name: &str) -> Result<Option<String>, String> {
        let safe_name: String = suggested_name
            .chars()
            .filter(|c| !matches!(c, '\\' | '/' | ':' | '*' | '?' | '"' | '<' | '>' | '|'))
            .collect();
        let safe_name = if safe_name.trim().is_empty() { "export.csv" } else { safe_name.trim() };
        let filters: &[(&str, &str)] = if safe_name.to_ascii_lowercase().ends_with(".zip") {
            &[("ZIP archive (*.zip)", "*.zip"), ("All files (*.*)", "*.*")]
        } else if safe_name.to_ascii_lowercase().ends_with(".json") {
            &[("JSON files (*.json)", "*.json"), ("All files (*.*)", "*.*")]
        } else {
            &[("CSV files (*.csv)", "*.csv"), ("All files (*.*)", "*.*")]
        };
        let filter_wide = build_filter_wide(filters);
        let mut buffer = vec![0u16; 32768];
        let name_wide: Vec<u16> = safe_name.encode_utf16().collect();
        let copy_len = name_wide.len().min(buffer.len() - 1);
        buffer[..copy_len].copy_from_slice(&name_wide[..copy_len]);

        let mut ofn: OPENFILENAMEW = unsafe { std::mem::zeroed() };
        ofn.lStructSize = size_of::<OPENFILENAMEW>() as u32;
        ofn.lpstrFilter = filter_wide.as_ptr();
        ofn.nFilterIndex = 1;
        ofn.lpstrFile = buffer.as_mut_ptr();
        ofn.nMaxFile = buffer.len() as u32;
        ofn.Flags = OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;

        let ok = unsafe { GetSaveFileNameW(&mut ofn) };
        if ok == 0 {
            let err = unsafe { CommDlgExtendedError() };
            if err == 0 {
                return Ok(None);
            }
            return Err(format!("保存位置选择器打开失败：0x{err:08X}"));
        }
        let end = buffer.iter().position(|&c| c == 0).unwrap_or(buffer.len());
        let selected = String::from_utf16_lossy(&buffer[..end]).trim().to_string();
        Ok((!selected.is_empty()).then_some(selected))
    }
}

#[tauri::command]
async fn choose_directory() -> Result<Option<String>, String> {
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(win_dialogs::pick_folder)
            .await
            .map_err(|error| format!("文件夹选择器任务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        Err("当前平台不支持本地文件夹选择器。".into())
    }
}

#[tauri::command]
async fn choose_file(app: AppHandle, file_kind: Option<String>, default_directory: Option<String>) -> Result<Option<String>, String> {
    #[cfg(windows)]
    {
        let selected = tauri::async_runtime::spawn_blocking(move || {
            let filters: &[(&str, &str)] = match file_kind.as_deref() {
                Some("backup") => &[("Local Media Manager backup (*.zip)", "*.zip"), ("All files (*.*)", "*.*")],
                Some("image") => &[("Image files", "*.jpg;*.jpeg;*.png;*.webp;*.gif;*.bmp"), ("All files (*.*)", "*.*")],
                Some("video") => &[("Video files", "*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.m4v;*.ts;*.webm"), ("All files (*.*)", "*.*")],
                Some("nfo") => &[("NFO files (*.nfo)", "*.nfo"), ("All files (*.*)", "*.*")],
                Some("executable") => &[("Applications (*.exe)", "*.exe"), ("All files (*.*)", "*.*")],
                Some("archive") => &[("Docker image archive (*.tar)", "*.tar"), ("All files (*.*)", "*.*")],
                Some("config") => &[("Configuration files", "*.json;*.zip"), ("All files (*.*)", "*.*")],
                _ => &[("All files (*.*)", "*.*")],
            };
            win_dialogs::pick_open_file(filters, default_directory.as_deref())
        })
        .await
        .map_err(|error| format!("文件选择器任务异常：{error}"))??;
        if let Some(ref path) = selected {
            app.state::<ApprovedDialogPaths>().approve_read(Path::new(path));
        }
        Ok(selected)
    }
    #[cfg(not(windows))]
    {
        let _ = (app, file_kind, default_directory);
        Err("当前平台不支持本地文件选择器。".into())
    }
}

#[tauri::command]
async fn choose_save_file(app: AppHandle, suggested_name: String) -> Result<Option<String>, String> {
    #[cfg(windows)]
    {
        let selected = tauri::async_runtime::spawn_blocking(move || win_dialogs::pick_save_file(&suggested_name))
            .await
            .map_err(|error| format!("保存位置选择器任务异常：{error}"))??;
        if let Some(ref path) = selected {
            app.state::<ApprovedDialogPaths>().approve_write(Path::new(path));
        }
        Ok(selected)
    }
    #[cfg(not(windows))]
    {
        let _ = (app, suggested_name);
        Err("当前平台不支持本地保存选择器。".into())
    }
}

fn decode_percent_utf8(input: &str) -> Result<String, String> {
    let bytes = input.as_bytes();
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%' {
            if i + 2 >= bytes.len() {
                return Err("路径编码无效。".into());
            }
            let hi = (bytes[i + 1] as char).to_digit(16).ok_or_else(|| "路径编码无效。".to_string())?;
            let lo = (bytes[i + 2] as char).to_digit(16).ok_or_else(|| "路径编码无效。".to_string())?;
            out.push(((hi << 4) | lo) as u8);
            i += 3;
        } else {
            out.push(bytes[i]);
            i += 1;
        }
    }
    String::from_utf8(out).map_err(|_| "路径不是有效的 UTF-8 编码。".to_string())
}

#[derive(Deserialize)]
struct LegacyWriteDownloadPayload {
    path: String,
    bytes: Vec<u8>,
}

#[tauri::command]
async fn write_download_file(app: AppHandle, request: Request<'_>) -> Result<(), String> {
    let (target_path, payload): (String, Vec<u8>) = match request.body() {
        InvokeBody::Raw(raw) => {
            let encoded = request
                .headers()
                .get("x-lmm-path")
                .and_then(|value| value.to_str().ok())
                .ok_or_else(|| "缺少保存路径请求头。".to_string())?;
            (decode_percent_utf8(encoded)?, raw.clone())
        }
        InvokeBody::Json(value) => {
            let parsed: LegacyWriteDownloadPayload =
                serde_json::from_value(value.clone()).map_err(|error| format!("保存参数无效：{error}"))?;
            (parsed.path, parsed.bytes)
        }
    };
    let target = PathBuf::from(&target_path);
    if !target.is_absolute() {
        return Err("保存位置必须是绝对路径。".to_string());
    }
    if !app.state::<ApprovedDialogPaths>().is_write_approved(&target) {
        return Err("拒绝写入未经用户保存对话框确认的路径。".to_string());
    }
    tauri::async_runtime::spawn_blocking(move || {
        std::fs::write(target, payload).map_err(|error| format!("保存文件失败：{error}"))
    })
    .await
    .map_err(|error| format!("保存文件任务异常：{error}"))?
}

#[tauri::command]
async fn choose_image_file(app: AppHandle) -> Result<Option<String>, String> {
    #[cfg(windows)]
    {
        let selected = tauri::async_runtime::spawn_blocking(|| {
            win_dialogs::pick_open_file(
                &[("Images (*.jpg;*.jpeg;*.png;*.webp;*.gif)", "*.jpg;*.jpeg;*.png;*.webp;*.gif")],
                None,
            )
        })
        .await
        .map_err(|error| format!("图片选择器任务异常：{error}"))??;
        if let Some(ref path) = selected {
            app.state::<ApprovedDialogPaths>().approve_read(Path::new(path));
        }
        Ok(selected)
    }
    #[cfg(not(windows))]
    {
        let _ = app;
        Err("当前平台不支持本地图片选择器。".into())
    }
}

#[tauri::command]
async fn read_image_file(app: AppHandle, path: String) -> Result<Response, String> {
    let candidate = PathBuf::from(&path);
    if !candidate.is_absolute() {
        return Err("图片路径必须是绝对路径。".into());
    }
    if !app.state::<ApprovedDialogPaths>().is_read_approved(&candidate) {
        return Err("拒绝读取未经用户文件对话框选中的本地文件。".into());
    }
    tauri::async_runtime::spawn_blocking(move || {
        let path = candidate;
        let extension = path
            .extension()
            .and_then(|value| value.to_str())
            .unwrap_or("")
            .to_ascii_lowercase();
        if !matches!(extension.as_str(), "jpg" | "jpeg" | "png" | "webp" | "gif") {
            return Err("不支持的图片扩展名。".into());
        }
        let metadata = fs::metadata(&path).map_err(|e| e.to_string())?;
        if metadata.len() > 64 * 1024 * 1024 {
            return Err("图片超过 64 MB 安全限制。".into());
        }
        let bytes = fs::read(path).map_err(|e| e.to_string())?;
        Ok(Response::new(bytes))
    })
    .await
    .map_err(|error| format!("读取图片任务异常：{error}"))?
}

fn build_binary_candidates(
    env_override: Option<OsString>,
    resource_dir: Option<PathBuf>,
    include_dev_fallbacks: bool,
    folder: &str,
    exe: &str,
) -> Vec<PathBuf> {
    let mut candidates = Vec::new();
    if let Some(path) = env_override {
        candidates.push(PathBuf::from(path));
    }
    if let Some(resources) = resource_dir {
        candidates.push(resources.join(folder).join(exe));
        candidates.push(resources.join("resources").join(folder).join(exe));
    }
    if include_dev_fallbacks {
        let manifest_dir = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
        candidates.push(manifest_dir.join("resources").join(folder).join(exe));
        let project = if folder == "bridge" { "LocalMediaManager.Bridge" } else { "LocalMediaManager.Migration" };
        candidates.push(
            manifest_dir
                .join("..")
                .join("backend")
                .join(project)
                .join("bin")
                .join("Debug")
                .join("net8.0")
                .join(exe),
        );
    }
    candidates
}

fn bridge_candidates_from(app: &impl Manager<tauri::Wry>) -> Vec<PathBuf> {
    build_binary_candidates(
        std::env::var_os("LMM_BRIDGE_PATH"),
        app.path().resource_dir().ok(),
        cfg!(debug_assertions),
        "bridge",
        "LocalMediaManager.Bridge.exe",
    )
}

fn migration_candidates_from(app: &impl Manager<tauri::Wry>) -> Vec<PathBuf> {
    build_binary_candidates(
        std::env::var_os("LMM_MIGRATION_PATH"),
        app.path().resource_dir().ok(),
        cfg!(debug_assertions),
        "migration",
        "LocalMediaManager.Migration.exe",
    )
}

fn configure_release_process(command: &mut Command, log_path: &Path) -> std::io::Result<()> {
    if cfg!(debug_assertions) {
        return Ok(());
    }
    if let Some(parent) = log_path.parent() {
        fs::create_dir_all(parent)?;
    }
    rotate_log(log_path)?;
    let output = OpenOptions::new().create(true).append(true).open(log_path)?;
    command.stdout(Stdio::from(output.try_clone()?)).stderr(Stdio::from(output));
    #[cfg(windows)]
    command.creation_flags(0x0800_0000);
    Ok(())
}

const MAX_LOG_BYTES: u64 = 5 * 1024 * 1024;

fn rotate_log_with_limit(path: &Path, max_bytes: u64) -> std::io::Result<()> {
    if path.metadata().map(|metadata| metadata.len()).unwrap_or(0) < max_bytes {
        return Ok(());
    }
    let rotated = path.with_extension("log.1");
    if rotated.exists() {
        fs::remove_file(&rotated)?;
    }
    fs::rename(path, rotated)
}

fn rotate_log(path: &Path) -> std::io::Result<()> {
    rotate_log_with_limit(path, MAX_LOG_BYTES)
}

struct RotatingLogWriter {
    path: PathBuf,
    max_bytes: u64,
    file: Option<fs::File>,
    written: u64,
}

impl RotatingLogWriter {
    fn new(path: PathBuf, max_bytes: u64) -> Self {
        Self {
            path,
            max_bytes: max_bytes.max(1),
            file: None,
            written: 0,
        }
    }

    fn ensure_open(&mut self) -> std::io::Result<()> {
        if self.file.is_some() {
            return Ok(());
        }
        if let Some(parent) = self.path.parent() {
            fs::create_dir_all(parent)?;
        }
        let _ = rotate_log_with_limit(&self.path, self.max_bytes);
        let file = OpenOptions::new().create(true).append(true).open(&self.path)?;
        let len = file.metadata().map(|metadata| metadata.len()).unwrap_or(0);
        self.file = Some(file);
        self.written = len;
        Ok(())
    }

    fn roll_now(&mut self) -> std::io::Result<()> {
        if let Some(mut file) = self.file.take() {
            let _ = file.flush();
        }
        let rotated = self.path.with_extension("log.1");
        let _ = fs::remove_file(&rotated);
        if fs::rename(&self.path, &rotated).is_err() {
            let file = OpenOptions::new()
                .create(true)
                .write(true)
                .truncate(true)
                .open(&self.path)?;
            self.file = Some(file);
            self.written = 0;
            return Ok(());
        }
        let file = OpenOptions::new().create(true).append(true).open(&self.path)?;
        self.file = Some(file);
        self.written = 0;
        Ok(())
    }

    fn write_chunk(&mut self, bytes: &[u8]) -> std::io::Result<()> {
        if bytes.is_empty() {
            return Ok(());
        }
        self.ensure_open()?;
        let mut offset = 0usize;
        while offset < bytes.len() {
            if self.written >= self.max_bytes {
                self.roll_now()?;
            }
            let remaining = (self.max_bytes - self.written) as usize;
            let take = remaining.min(bytes.len() - offset).max(1);
            let slice = &bytes[offset..offset + take];
            if let Some(file) = self.file.as_mut() {
                file.write_all(slice)?;
                file.flush()?;
                self.written = self.written.saturating_add(slice.len() as u64);
            }
            offset += slice.len();
        }
        Ok(())
    }
}

fn spawn_pipe_log_pump<R: Read + Send + 'static>(
    mut reader: R,
    writer: Arc<Mutex<RotatingLogWriter>>,
) {
    thread::spawn(move || {
        let mut buffer = [0u8; 8192];
        loop {
            match reader.read(&mut buffer) {
                Ok(0) => break,
                Ok(count) => {
                    let mut guard = writer.lock().unwrap_or_else(|poison| poison.into_inner());
                    let _ = guard.write_chunk(&buffer[..count]);
                }
                Err(_) => break,
            }
        }
    });
}

fn attach_rotating_process_logs(child: &mut Child, log_path: PathBuf, max_bytes: u64) {
    let writer = Arc::new(Mutex::new(RotatingLogWriter::new(log_path, max_bytes)));
    if let Some(stdout) = child.stdout.take() {
        spawn_pipe_log_pump(stdout, Arc::clone(&writer));
    }
    if let Some(stderr) = child.stderr.take() {
        spawn_pipe_log_pump(stderr, writer);
    }
}

fn desktop_log_path(app: &AppHandle) -> PathBuf {
    log_root(app).join("desktop.log")
}

fn append_desktop_log_to(path: &Path, message: &str) {
    if let Some(parent) = path.parent() {
        let _ = fs::create_dir_all(parent);
    }
    let _ = rotate_log(path);
    let Ok(mut file) = OpenOptions::new().create(true).append(true).open(path) else {
        return;
    };
    let now = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default();
    let _ = writeln!(
        file,
        "[{}.{:03} pid={}] {}",
        now.as_secs(),
        now.subsec_millis(),
        std::process::id(),
        message
    );
}

fn append_desktop_log(app: &AppHandle, message: &str) {
    append_desktop_log_to(&desktop_log_path(app), message);
}

#[derive(Debug, PartialEq)]
enum BridgePortState {
    Available,
    LocalMediaManager,
    UnknownService,
}

#[tauri::command]
async fn open_directory_local(path: String) -> Result<String, String> {
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            let value = path.trim();
            if value.is_empty() {
                return Err("目录路径为空。".into());
            }
            let directory = PathBuf::from(value);
            if !directory.is_absolute() {
                return Err("目录路径必须是绝对路径。".into());
            }
            if !directory.is_dir() {
                return Err("目录不存在或不可访问。".into());
            }
            Command::new("explorer.exe")
                .arg(directory.as_os_str())
                .spawn()
                .map_err(|_| "无法启动 Windows 文件资源管理器。".to_string())?;
            Ok("已打开目录。".into())
        })
        .await
        .map_err(|error| format!("打开目录任务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = path;
        Err("当前平台不支持打开本地目录。".into())
    }
}

#[cfg(windows)]
fn format_reveal_argument(path: &Path) -> String {
    format!("/select,\"{}\"", path.display())
}

#[tauri::command]
async fn reveal_file_local(path: String) -> Result<String, String> {
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            let value = path.trim();
            if value.is_empty() {
                return Err("文件路径为空。".into());
            }
            let file = PathBuf::from(value);
            if !file.is_absolute() {
                return Err("文件路径必须是绝对路径。".into());
            }
            if !file.is_file() {
                return Err("文件不存在或不可访问。".into());
            }
            let argument = format_reveal_argument(&file);
            Command::new("explorer.exe")
                .raw_arg(argument)
                .spawn()
                .map_err(|_| "无法启动 Windows 文件资源管理器。".to_string())?;
            Ok("已定位文件。".into())
        })
        .await
        .map_err(|error| format!("定位文件任务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = path;
        Err("当前平台不支持定位本地文件。".into())
    }
}

#[tauri::command]
async fn open_url_local(url: String) -> Result<String, String> {
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            let value = url.trim();
            let Some((scheme, remainder)) = value.split_once("://") else {
                return Err("仅支持有效的 HTTP 或 HTTPS 网址。".into());
            };
            if !matches!(scheme.to_ascii_lowercase().as_str(), "http" | "https")
                || remainder.is_empty()
                || remainder.chars().any(|character| character.is_whitespace() || character.is_control())
                || remainder.split(['/', '?', '#']).next().is_none_or(|host| host.is_empty())
            {
                return Err("仅支持有效的 HTTP 或 HTTPS 网址。".into());
            }
            use windows_sys::Win32::UI::Shell::ShellExecuteW;
            use windows_sys::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;
            let verb = win_dialogs::to_wide_nul("open");
            let target = win_dialogs::to_wide_nul(value);
            let result = unsafe {
                ShellExecuteW(
                    std::ptr::null_mut(),
                    verb.as_ptr(),
                    target.as_ptr(),
                    std::ptr::null(),
                    std::ptr::null(),
                    SW_SHOWNORMAL,
                )
            };
            if (result as isize) <= 32 {
                return Err("无法使用系统默认程序打开网址。".into());
            }
            Ok("已用系统默认程序打开网址。".into())
        })
        .await
        .map_err(|error| format!("打开网址任务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = url;
        Err("当前平台不支持打开本地网址。".into())
    }
}

#[tauri::command]
async fn launch_downloaded_installer(app: AppHandle, path: String) -> Result<String, String> {
    if is_portable_mode() {
        return Err("当前为绿色免安装便携版，为避免向开始菜单与注册表写入安装记录，已禁用自动运行安装程序；请前往 GitHub 发布页下载新版便携版 .zip 解压覆盖程序文件（保留 portable-data 目录即可）。".into());
    }
    #[cfg(windows)]
    {
        let trimmed = path.trim().to_string();
        if trimmed.is_empty() {
            return Err("安装包路径不能为空。".into());
        }
        let target_path = std::path::PathBuf::from(&trimmed);
        let canonical_target = std::fs::canonicalize(&target_path)
            .map_err(|_| "未找到已下载的安装包文件。".to_string())?;
        if !canonical_target.is_file() {
            return Err("目标安装包不是有效文件。".into());
        }
        let allowed_root = std::env::temp_dir().join("LocalMediaManager").join("updates");
        let canonical_root = std::fs::canonicalize(&allowed_root)
            .map_err(|_| "更新临时目录不存在，请重新下载安装包。".to_string())?;
        if !canonical_target.starts_with(&canonical_root) {
            return Err("安全校验拒绝：只能启动受控更新目录中的官方安装包。".into());
        }
        let file_name = canonical_target
            .file_name()
            .and_then(|value| value.to_str())
            .unwrap_or_default()
            .to_ascii_lowercase();
        if !file_name.ends_with("_x64-setup.exe") {
            return Err("安全校验拒绝：仅允许启动官方 x64 安装程序。".into());
        }
        let launch_str = target_path.to_string_lossy().to_string();
        tauri::async_runtime::spawn_blocking(move || {
            use windows_sys::Win32::UI::Shell::ShellExecuteW;
            use windows_sys::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;
            let verb = win_dialogs::to_wide_nul("open");
            let target = win_dialogs::to_wide_nul(&launch_str);
            let result = unsafe {
                ShellExecuteW(
                    std::ptr::null_mut(),
                    verb.as_ptr(),
                    target.as_ptr(),
                    std::ptr::null(),
                    std::ptr::null(),
                    SW_SHOWNORMAL,
                )
            };
            if (result as isize) <= 32 {
                return Err("无法启动安装程序，请前往临时目录手动运行或前往发布页下载。".to_string());
            }
            Ok::<(), String>(())
        })
        .await
        .map_err(|error| format!("启动安装程序异常：{error}"))??;

        append_desktop_log(&app, "update_installer_launched_exiting");
        let exit_handle = app.clone();
        std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_millis(350));
            cancel_watchdog_state(&exit_handle);
            flush_main_window_state(&exit_handle);
            exit_handle.exit(0);
        });
        Ok("已启动安装程序，正在退出当前软件以完成覆盖升级。".into())
    }
    #[cfg(not(windows))]
    {
        let _ = (app, path);
        Err("仅 Windows 桌面端支持自动启动安装程序。".into())
    }
}

fn validate_http_url(raw: &str) -> Result<tauri::Url, String> {
    let trimmed = raw.trim();
    if trimmed.is_empty()
        || trimmed.chars().any(|c| c.is_whitespace() || c.is_control())
    {
        return Err("Amane 服务地址格式无效。".into());
    }
    let parsed = tauri::Url::parse(trimmed).map_err(|_| "Amane 服务地址必须是合法的 HTTP 或 HTTPS 网址。".to_string())?;
    if !matches!(parsed.scheme(), "http" | "https") || parsed.host_str().is_none() || !parsed.username().is_empty() {
        return Err("仅支持不含账号密码的 HTTP 或 HTTPS 网址。".into());
    }
    Ok(parsed)
}

fn build_amane_autologin_script(token: &str) -> String {
    let trimmed = token.trim();
    if trimmed.is_empty() {
        return String::new();
    }
    let json_token = serde_json::to_string(trimmed).unwrap_or_else(|_| "\"\"".to_string());
    format!(
        r#"(function(){{
  try {{
    var tk = {json_token};
    var sig = tk.length + ':' + tk.slice(0, 4) + ':' + tk.slice(-4);
    if (window.sessionStorage.getItem('__lmm_amane_autologin') === sig) return;
    var ok = false;
    try {{
      var xhr = new XMLHttpRequest();
      xhr.open('GET', '/api/system/desktop', false);
      xhr.withCredentials = true;
      xhr.setRequestHeader('Authorization', 'Bearer ' + tk);
      xhr.send(null);
      if (xhr.status >= 200 && xhr.status < 300) {{
        ok = true;
        window.sessionStorage.setItem('__lmm_amane_autologin', sig);
      }}
    }} catch (_syncErr) {{}}
    if (!ok) {{
      fetch('/api/system/desktop', {{
        headers: {{ Authorization: 'Bearer ' + tk }},
        credentials: 'same-origin'
      }}).then(function(res){{
        if (res && res.ok) {{
          window.sessionStorage.setItem('__lmm_amane_autologin', sig);
          window.location.reload();
        }}
      }}).catch(function(){{}});
    }}
  }} catch (_e) {{}}
}})();"#
    )
}

#[tauri::command]
async fn open_amane_web_window(app: AppHandle, url: String, token: String) -> Result<String, String> {
    let parsed = validate_http_url(&url)?;
    if let Some(existing) = app.get_webview_window("lmm-amane-web") {
        let _ = existing.close();
    }
    let script = build_amane_autologin_script(&token);
    let mut builder = tauri::WebviewWindowBuilder::new(
        &app,
        "lmm-amane-web",
        tauri::WebviewUrl::External(parsed),
    )
    .title("Amane 管理控制台")
    .inner_size(1280.0, 820.0)
    .center();
    if let Some(webview_dir) = portable_webview_data_dir() {
        let _ = fs::create_dir_all(&webview_dir);
        builder = builder.data_directory(webview_dir);
    }
    if !script.is_empty() {
        builder = builder.initialization_script(&script);
    }
    builder
        .build()
        .map_err(|error| format!("打开 Amane 网页窗口失败：{error}"))?;
    Ok(if token.trim().is_empty() {
        "已打开 Amane 网页窗口（未填写 Token）。".into()
    } else {
        "已打开 Amane 网页窗口并自动填入登录凭证。".into()
    })
}

fn normalize_media_extension(extension: &str) -> String {
    let trimmed = extension.trim().trim_start_matches('.');
    if !trimmed.is_empty() && trimmed.len() <= 12 && trimmed.chars().all(|c| c.is_ascii_alphanumeric()) {
        format!(".{}", trimmed.to_ascii_lowercase())
    } else {
        ".mp4".to_string()
    }
}

#[cfg(windows)]
fn remote_player_arguments(
    player_path: &Path,
    normalized_extension: &str,
    relay_url: &str,
    use_associated_template: bool,
) -> Vec<String> {
    if playback_relay::is_xmp_player(player_path) {
        return vec![playback_relay::encode_thunder_url(relay_url)];
    }
    if use_associated_template {
        default_player_arguments(normalized_extension, relay_url, true)
    } else {
        vec![relay_url.to_string()]
    }
}

#[cfg(windows)]
fn stage_external_subtitle_file(file_name: &str, content: &str) -> Result<PathBuf, String> {
    let dir = portable_cache_dir()
        .unwrap_or_else(std::env::temp_dir)
        .join("lmm-external-subtitles");
    std::fs::create_dir_all(&dir).map_err(|e| format!("创建临时字幕目录失败：{e}"))?;
    // Best-effort cleanup of stale staged subtitle files older than 24 hours.
    if let Ok(entries) = std::fs::read_dir(&dir) {
        let cutoff = std::time::SystemTime::now()
            .checked_sub(std::time::Duration::from_secs(24 * 60 * 60));
        for entry in entries.flatten() {
            if let (Some(limit), Ok(meta)) = (cutoff, entry.metadata()) {
                if meta.is_file() {
                    if let Ok(modified) = meta.modified() {
                        if modified < limit {
                            let _ = std::fs::remove_file(entry.path());
                        }
                    }
                }
            }
        }
    }
    let clean_name: String = Path::new(file_name)
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("subtitle.srt")
        .chars()
        .map(|c| match c {
            '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*' => '_',
            c if c.is_control() => '_',
            _ => c,
        })
        .collect();
    let trimmed = clean_name.trim_matches(|c| c == '.' || c == ' ');
    let final_name = if trimmed.is_empty() { "subtitle.srt" } else { trimmed };
    let stamp = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis())
        .unwrap_or(0);
    let path = dir.join(format!("{stamp}_{final_name}"));
    std::fs::write(&path, content.as_bytes()).map_err(|e| format!("写入临时字幕文件失败：{e}"))?;
    Ok(path)
}

#[cfg(windows)]
fn append_external_subtitle_argument(player_path: &Path, arguments: &mut Vec<String>, subtitle_path: &Path) {
    let exe = player_path
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("")
        .to_ascii_lowercase();
    let sub = subtitle_path.to_string_lossy().to_string();
    if exe.contains("potplayer") {
        arguments.push(format!("/sub={sub}"));
    } else if exe.contains("vlc") || exe.contains("mpv") {
        arguments.push(format!("--sub-file={sub}"));
    } else if exe.contains("mpc-hc") || exe.contains("mpc-be") || exe.contains("mpc64") {
        arguments.push("/sub".to_string());
        arguments.push(sub);
    }
}

#[tauri::command]
async fn open_media(
    player_path: String,
    source: String,
    extension: String,
    remote: bool,
    subtitle_file_name: Option<String>,
    subtitle_content: Option<String>,
) -> Result<(), String> {
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || {
            let normalized_extension = normalize_media_extension(&extension);
            if remote {
                playback_relay::parse_upstream_url(&source).map_err(|_| "远程播放地址无效。".to_string())?;
            } else if !Path::new(&source).is_file() {
                return Err("本地视频文件不存在。".into());
            }
            let (path, use_associated_template) = if !player_path.trim().is_empty() {
                let path = PathBuf::from(player_path.trim());
                let is_associated = default_player_for_extension(&normalized_extension).is_some_and(|associated| {
                    associated.to_string_lossy().eq_ignore_ascii_case(&path.to_string_lossy())
                });
                (path, is_associated)
            } else {
                match default_player_for_extension(&normalized_extension) {
                    Some(path) => (path, true),
                    None => {
                        use windows_sys::Win32::UI::Shell::{OAIF_ALLOW_REGISTRATION, OPENASINFO, SHOpenWithDialog};
                        let chooser_file = format!("LMM playback{}", normalized_extension);
                        let chooser_wide: Vec<u16> = chooser_file.encode_utf16().chain(std::iter::once(0)).collect();
                        let info = OPENASINFO {
                            pcszFile: chooser_wide.as_ptr(),
                            pcszClass: std::ptr::null(),
                            oaifInFlags: OAIF_ALLOW_REGISTRATION,
                        };
                        let result = unsafe { SHOpenWithDialog(std::ptr::null_mut(), &info) };
                        if result < 0 {
                            return Err(format!("Windows 选择应用界面启动失败：HRESULT 0x{:08X}", result as u32));
                        }
                        return Ok(());
                    }
                }
            };
            let exists = path.is_file();
            if !exists {
                if std::env::var("LMM_DESKTOP_TEST_MODE").ok().as_deref() == Some("1") {
                    let safe_source = if remote {
                        format!("{}?ticket=REDACTED", source.split('?').next().unwrap_or(&source))
                    } else {
                        source.clone()
                    };
                    eprintln!(
                        "PlaybackSourceType={} PlayerPath={} PlayerExists=false LaunchAttempt=true Source={}",
                        if remote { "HttpStream" } else { "LocalFile" },
                        path.display(),
                        safe_source
                    );
                }
                return Err("配置的外部播放器不存在。".into());
            }
            let (launch_source, mut arguments) = if remote {
                let relay_url = playback_relay::register_remote_stream(&source, &normalized_extension)?;
                let arguments = remote_player_arguments(&path, &normalized_extension, &relay_url, use_associated_template);
                (relay_url, arguments)
            } else if use_associated_template {
                (source.clone(), default_player_arguments(&normalized_extension, &source, false))
            } else {
                (source.clone(), vec![source.clone()])
            };
            if let Some(sub_content) = subtitle_content.as_deref().filter(|s| !s.is_empty()) {
                let sub_name = subtitle_file_name.as_deref().unwrap_or("subtitle.srt");
                if let Ok(staged_sub) = stage_external_subtitle_file(sub_name, sub_content) {
                    append_external_subtitle_argument(&path, &mut arguments, &staged_sub);
                }
            }
            if std::env::var("LMM_DESKTOP_TEST_MODE").ok().as_deref() == Some("1") {
                let safe_source = if remote {
                    playback_relay::redact_relay_url(&launch_source)
                } else {
                    launch_source
                };
                eprintln!(
                    "PlaybackSourceType={} PlayerPath={} PlayerExists={} LaunchAttempt=true Source={}",
                    if remote { "HttpStream" } else { "LocalFile" },
                    path.display(),
                    exists,
                    safe_source
                );
            }
            let child = Command::new(path).args(&arguments).spawn().map_err(|e| format!("外部播放器启动失败：{e}"))?;
            if std::env::var("LMM_DESKTOP_TEST_MODE").ok().as_deref() == Some("1") {
                eprintln!("LaunchResult=success PlayerPID={}", child.id());
            }
            Ok(())
        })
        .await
        .map_err(|error| format!("播放器启动任务异常：{error}"))?
    }
    #[cfg(not(windows))]
    {
        let _ = (player_path, source, extension, remote, subtitle_file_name, subtitle_content);
        Err("PlatformNotSupported: Windows 外部播放器仅支持 Windows Desktop。".into())
    }
}

#[cfg(windows)]
fn default_player_for_extension(extension: &str) -> Option<PathBuf> {
    use windows_sys::Win32::UI::Shell::{ASSOCF_NONE, ASSOCSTR_EXECUTABLE, AssocQueryStringW};
    let ext = if extension.starts_with('.') {
        extension.to_ascii_lowercase()
    } else {
        format!(".{extension}").to_ascii_lowercase()
    };
    let wide: Vec<u16> = ext.encode_utf16().chain(std::iter::once(0)).collect();
    let mut chars = 0u32;
    let hr = unsafe { AssocQueryStringW(ASSOCF_NONE, ASSOCSTR_EXECUTABLE, wide.as_ptr(), std::ptr::null(), std::ptr::null_mut(), &mut chars) };
    if chars == 0 || (hr < 0 && hr != 0x8007007a_u32 as i32) {
        return None;
    }
    let mut buffer = vec![0u16; chars as usize + 1];
    let mut capacity = buffer.len() as u32;
    let hr = unsafe { AssocQueryStringW(ASSOCF_NONE, ASSOCSTR_EXECUTABLE, wide.as_ptr(), std::ptr::null(), buffer.as_mut_ptr(), &mut capacity) };
    if hr < 0 {
        return None;
    }
    let end = buffer.iter().position(|value| *value == 0).unwrap_or(buffer.len());
    let path = PathBuf::from(String::from_utf16_lossy(&buffer[..end]));
    path.is_file().then_some(path)
}

#[cfg(windows)]
fn default_player_arguments(extension: &str, source: &str, remote: bool) -> Vec<String> {
    use windows_sys::Win32::Foundation::LocalFree;
    use windows_sys::Win32::UI::Shell::{ASSOCF_NONE, ASSOCSTR_COMMAND, AssocQueryStringW, CommandLineToArgvW};

    let ext = if extension.starts_with('.') {
        extension.to_ascii_lowercase()
    } else {
        format!(".{extension}").to_ascii_lowercase()
    };
    let wide: Vec<u16> = ext.encode_utf16().chain(std::iter::once(0)).collect();
    let mut chars = 0u32;
    let hr = unsafe { AssocQueryStringW(ASSOCF_NONE, ASSOCSTR_COMMAND, wide.as_ptr(), std::ptr::null(), std::ptr::null_mut(), &mut chars) };
    if chars == 0 || (hr < 0 && hr != 0x8007007a_u32 as i32) {
        return vec![source.to_string()];
    }
    let mut command = vec![0u16; chars as usize + 1];
    let mut capacity = command.len() as u32;
    if unsafe { AssocQueryStringW(ASSOCF_NONE, ASSOCSTR_COMMAND, wide.as_ptr(), std::ptr::null(), command.as_mut_ptr(), &mut capacity) } < 0 {
        return vec![source.to_string()];
    }
    let mut argc = 0i32;
    let argv = unsafe { CommandLineToArgvW(command.as_ptr(), &mut argc) };
    if argv.is_null() || argc < 1 {
        return vec![source.to_string()];
    }
    let parts: Vec<String> = unsafe { std::slice::from_raw_parts(argv, argc as usize) }
        .iter()
        .map(|value| {
            let mut len = 0usize;
            while unsafe { *value.add(len) } != 0 {
                len += 1;
            }
            String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(*value, len) })
        })
        .collect();
    let _ = unsafe { LocalFree(argv.cast()) };
    expand_player_arguments(&parts[1..], source, remote)
}

#[cfg(windows)]
fn expand_player_arguments(template: &[String], source: &str, remote: bool) -> Vec<String> {
    let mut inserted = false;
    let mut arguments: Vec<String> = template
        .iter()
        .filter_map(|argument| {
            if argument == "%*" {
                return None;
            }
            let replacement = argument.replace("%1", source).replace("%L", source).replace("%l", source);
            if replacement != *argument {
                inserted = true;
            }
            Some(replacement)
        })
        .collect();
    if !inserted {
        arguments.push(source.to_string());
    }
    if remote {
        // Some file associations append local-file origin markers to the open verb.
        // They must not accompany a signed HTTP playback URL.
        let mut index = 0;
        while index + 1 < arguments.len() {
            let local_origin = (arguments[index].eq_ignore_ascii_case("/sopenfrom")
                && arguments[index + 1].eq_ignore_ascii_case("WndExplr"))
                || (arguments[index].eq_ignore_ascii_case("/sstartfrom")
                    && arguments[index + 1].eq_ignore_ascii_case("LocalFile"));
            if local_origin {
                arguments.drain(index..index + 2);
            } else {
                index += 1;
            }
        }
    }
    arguments
}

fn bridge_port_state() -> BridgePortState {
    let address = SocketAddr::from(([127, 0, 0, 1], 47831));
    let Ok(mut stream) = TcpStream::connect_timeout(&address, Duration::from_millis(250)) else {
        return BridgePortState::Available;
    };
    let _ = stream.set_read_timeout(Some(Duration::from_millis(500)));
    let _ = stream.set_write_timeout(Some(Duration::from_millis(500)));
    if stream
        .write_all(b"GET /health HTTP/1.1\r\nHost: 127.0.0.1:47831\r\nConnection: close\r\n\r\n")
        .is_err()
    {
        return BridgePortState::UnknownService;
    }

    let mut response = Vec::with_capacity(4096);
    let mut chunk = [0u8; 2048];
    while response.len() < 16 * 1024 {
        match stream.read(&mut chunk) {
            Ok(0) => break,
            Ok(read) => response.extend_from_slice(&chunk[..read]),
            Err(_) => break,
        }
    }
    if is_local_media_manager_health(&response) {
        BridgePortState::LocalMediaManager
    } else {
        BridgePortState::UnknownService
    }
}

fn is_local_media_manager_health(response: &[u8]) -> bool {
    let text = String::from_utf8_lossy(response);
    text.starts_with("HTTP/1.1 200")
        && text.contains("\"product\":\"Local Media Manager\"")
        && text.contains("\"status\":\"ok\"")
}

static VC_RUNTIME_DIALOG_SHOWN: std::sync::atomic::AtomicBool =
    std::sync::atomic::AtomicBool::new(false);

fn check_missing_vc_dlls(system32: &Path) -> Vec<&'static str> {
    const REQUIRED: [&str; 3] = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll"];
    if !system32.is_dir() {
        return Vec::new();
    }
    REQUIRED
        .iter()
        .copied()
        .filter(|name| !system32.join(name).is_file())
        .collect()
}

#[cfg(windows)]
fn system32_dir() -> PathBuf {
    let win_dir = std::env::var_os("SystemRoot")
        .or_else(|| std::env::var_os("WINDIR"))
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("C:\\Windows"));
    win_dir.join("System32")
}

#[cfg(windows)]
fn open_url_shell(url: &str) {
    use windows_sys::Win32::UI::Shell::ShellExecuteW;
    use windows_sys::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;
    let verb = win_dialogs::to_wide_nul("open");
    let target = win_dialogs::to_wide_nul(url);
    unsafe {
        ShellExecuteW(
            std::ptr::null_mut(),
            verb.as_ptr(),
            target.as_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            SW_SHOWNORMAL,
        );
    }
}

#[cfg(windows)]
fn show_windows_error_dialog(title: &str, message: &str, download_url: Option<&str>) {
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        IDYES, MB_ICONERROR, MB_OK, MB_YESNO, MessageBoxW,
    };
    let title_w = win_dialogs::to_wide_nul(title);
    let body = if let Some(url) = download_url {
        format!("{message}\n\n是否立即打开官方下载页面？\n{url}")
    } else {
        message.to_string()
    };
    let body_w = win_dialogs::to_wide_nul(&body);
    let flags = if download_url.is_some() {
        MB_YESNO | MB_ICONERROR
    } else {
        MB_OK | MB_ICONERROR
    };
    let clicked = unsafe {
        MessageBoxW(
            std::ptr::null_mut(),
            body_w.as_ptr(),
            title_w.as_ptr(),
            flags,
        )
    };
    if let Some(url) = download_url {
        if clicked == IDYES {
            open_url_shell(url);
        }
    }
}

fn init_tray(app: &tauri::App) -> tauri::Result<()> {
    let show = MenuItem::with_id(app, "show", "显示主窗口", true, None::<&str>)?;
    let hide = MenuItem::with_id(app, "hide", "隐藏主窗口", true, None::<&str>)?;
    let quit = MenuItem::with_id(app, "quit", "退出", true, None::<&str>)?;
    let menu = Menu::with_items(app, &[&show, &hide, &quit])?;
    let tray = TrayIconBuilder::new()
        .tooltip("Local Media Manager")
        .menu(&menu)
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id.as_ref() {
            "show" => {
                let _ = show_main_window(app.clone());
            }
            "hide" => {
                let _ = hide_main_window(app.clone());
            }
            "quit" => {
                let (frontend_ready, pending) = watchdog_flags(app);
                append_desktop_log(
                    app,
                    &format!(
                        "tray_quit_requested frontend_ready={frontend_ready} pending={pending}"
                    ),
                );
                if !arm_exit_watchdog(app, "tray_quit") {
                    let _ = app.emit("lmm-tray-quit", ());
                }
            }
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            if let TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            } = event
            {
                let _ = show_main_window(tray.app_handle().clone());
            }
        });
    if let Some(icon) = app.default_window_icon() {
        tray.icon(icon.clone()).build(app)?;
    } else {
        tray.build(app)?;
    }
    Ok(())
}

const WEBVIEW2_LOOPBACK_BYPASS_ARG: &str = "--proxy-bypass-list=127.0.0.1;localhost;[::1];<local>";

pub(crate) fn merge_webview2_proxy_bypass_args(existing: Option<&str>) -> String {
    let trimmed = existing.unwrap_or("").trim();
    if trimmed.is_empty() {
        return WEBVIEW2_LOOPBACK_BYPASS_ARG.to_string();
    }
    let lower = trimmed.to_ascii_lowercase();
    if lower.contains("--proxy-bypass-list=") || lower.contains("--no-proxy-server") {
        return trimmed.to_string();
    }
    format!("{} {}", trimmed, WEBVIEW2_LOOPBACK_BYPASS_ARG)
}

#[cfg(target_os = "windows")]
fn ensure_webview2_loopback_proxy_bypass() {
    let existing = std::env::var("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS").ok();
    let merged = merge_webview2_proxy_bypass_args(existing.as_deref());
    if existing.as_deref() != Some(merged.as_str()) {
        // Safe: invoked synchronously at the very start of run() before spawning any threads.
        unsafe {
            std::env::set_var("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", merged);
        }
    }
}

#[cfg(target_os = "windows")]
fn prepare_portable_environment() -> Result<(), String> {
    let Some(portable_dir) = portable_root() else {
        return Ok(());
    };
    let data_dir = validate_portable_root_writable(&portable_dir)?;
    let webview_dir = data_dir.join("webview2");
    let cache_dir = data_dir.join("cache");
    fs::create_dir_all(&webview_dir)
        .map_err(|error| format!("无法创建便携版浏览器缓存目录：{error}"))?;
    fs::create_dir_all(&cache_dir)
        .map_err(|error| format!("无法创建便携版临时缓存目录：{error}"))?;
    // Safe: invoked synchronously at the very start of run() before spawning any threads.
    unsafe {
        std::env::set_var("WEBVIEW2_USER_DATA_FOLDER", &webview_dir);
    }
    Ok(())
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    #[cfg(target_os = "windows")]
    ensure_webview2_loopback_proxy_bypass();

    #[cfg(target_os = "windows")]
    if let Err(error) = prepare_portable_environment() {
        let test_mode = std::env::var("LMM_DESKTOP_TEST_MODE").ok().as_deref() == Some("1");
        if !test_mode {
            show_windows_error_dialog("便携版目录不可写 - Local Media Manager", &error, None);
        }
        eprintln!("portable initialization failed: {error}");
        std::process::exit(1);
    }

    let app = tauri::Builder::default()
        .invoke_handler(tauri::generate_handler![
            bridge_session_token,
            get_client_runtime,
            save_client_runtime,
            get_client_playback,
            save_client_playback,
            mark_frontend_ready,
            pause_exit_watchdog,
            cancel_exit_watchdog,
            close_local_media_manager,
            hide_main_window,
            show_main_window,
            open_media,
            choose_directory,
            choose_file,
            choose_save_file,
            write_download_file,
            choose_image_file,
            read_image_file,
            open_directory_local,
            reveal_file_local,
            open_url_local,
            launch_downloaded_installer,
            open_amane_web_window,
            docker_scrapers::get_local_docker_scrapers_status,
            docker_scrapers::check_local_scraper_ports,
            docker_scrapers::get_local_docker_scraper_logs,
            docker_scrapers::launch_docker_desktop,
            docker_scrapers::deploy_local_docker_scrapers,
            docker_scrapers::control_local_docker_scrapers,
            docker_scrapers::load_local_docker_scraper_archive,
            docker_scrapers::collect_desktop_log_snapshot
        ])
        .setup(|app| {
            let test_mode = std::env::var("LMM_DESKTOP_TEST_MODE").ok().as_deref() == Some("1");
            app.manage(StartupWindowReveal(Mutex::new(StartupWindowRevealState::default())));
            if !test_mode {
                win_splash::show();
            }
            if app.get_webview_window("main").is_none() {
                if let Some(window_config) = app.config().app.windows.first().cloned() {
                    let mut builder = tauri::WebviewWindowBuilder::from_config(app.handle(), &window_config)?;
                    if !test_mode {
                        builder = builder.visible(false);
                    }
                    if let Some(webview_dir) = portable_webview_data_dir() {
                        fs::create_dir_all(&webview_dir)
                            .map_err(|error| format!("无法创建便携版浏览器缓存目录：{error}"))?;
                        builder = builder.data_directory(webview_dir);
                    }
                    builder.build()?;
                }
            }
            let _ = clear_remote_auth_secrets(app.handle());
            if test_mode {
                if let Some(window) = app.get_webview_window("main") {
                    let _ = window.set_title("Local Media Manager [Docker Test]");
                }
            } else {
                // Safety fallback: never leave the main window hidden if WebView2 takes unusually long or fails to signal ready.
                let fallback_app = app.handle().clone();
                thread::spawn(move || {
                    thread::sleep(Duration::from_secs(12));
                    if !APP_EXITING.load(Ordering::SeqCst) {
                        reveal_main_window_and_close_splash(&fallback_app);
                    }
                });
            }
            app.manage(MainWindowGeometry(Mutex::new(None)));
            app.manage(ExitWatchdog(Mutex::new(ExitWatchdogState::default())));
            restore_and_track_main_window(app, test_mode);
            app.manage(BridgeProcess(Mutex::new(None)));
            app.manage(BridgeSessionToken(Mutex::new(String::new())));
            app.manage(BridgeLifecycle(Mutex::new(())));
            app.manage(BridgeJobObject::create());
            app.manage(ApprovedDialogPaths::default());
            // Always create the system tray icon in both Local and Remote modes so
            // minimizing/closing to tray can always be restored or exited cleanly.
            init_tray(app)?;

            // A configured remote Server owns its own workers and database. In that mode
            // the desktop shell must not start the bundled Bridge or Migration process.
            let runtime = read_runtime(&app.handle());
            let remote = runtime.server_mode.eq_ignore_ascii_case("Remote")
                || std::env::var("LMM_REMOTE_SERVER_URL")
                    .ok()
                    .filter(|value| !value.trim().is_empty())
                    .is_some();
            append_desktop_log(
                app.handle(),
                &format!(
                    "desktop_startup version={} mode={} portable={} server_url={}",
                    env!("CARGO_PKG_VERSION"),
                    if remote { "Remote" } else { "Local" },
                    is_portable_mode(),
                    summarize_server_url(&runtime.server_url)
                ),
            );
            if remote {
                println!(
                    "ClientRuntime mode=Remote ServerUrl={}",
                    summarize_server_url(&runtime.server_url)
                );
                return Ok(());
            }
            #[cfg(windows)]
            if !test_mode {
                let cleanup_app = app.handle().clone();
                thread::spawn(move || {
                    if let Ok(stack) = scraper_stack_dir(&cleanup_app) {
                        let docker_up = matches!(
                            run_docker_command_short(None, &["info", "--format", "{{.ServerVersion}}"]),
                            Ok(ref out) if out.status.success()
                        );
                        if cleanup_legacy_javinizer_in_stack(&stack, docker_up) {
                            append_desktop_log(&cleanup_app, "startup_legacy_javinizer_auto_cleaned");
                        }
                    }
                });
            }
            #[cfg(windows)]
            if !test_mode {
                let missing_vc = check_missing_vc_dlls(&system32_dir());
                if !missing_vc.is_empty() {
                    let message = format!(
                        "本机缺少 Microsoft Visual C++ 2015-2022 运行库 (x64) 组件（{}），本地媒体服务无法启动。\n\n请下载并安装 vc_redist.x64.exe 后重新打开本软件。",
                        missing_vc.join("、")
                    );
                    VC_RUNTIME_DIALOG_SHOWN.store(true, std::sync::atomic::Ordering::SeqCst);
                    show_windows_error_dialog(
                        "缺少运行环境 - Local Media Manager",
                        &message,
                        Some("https://aka.ms/vs/17/release/vc_redist.x64.exe"),
                    );
                    return Err(message.into());
                }
            }
            let data_root = match data_root(&app.handle()) {
                Ok(root) => root,
                Err(error) => return Err(error.into()),
            };
            if let Err(error) = ensure_data_root(&data_root) {
                return Err(error.into());
            }
            // Pre-publish the Bridge session token immediately and launch the single-process
            // auto-migrating Bridge on a background thread so the main window enters its WebView2
            // event loop instantly instead of freezing as a blank dark rectangle during startup.
            let pre_token = Uuid::new_v4().simple().to_string();
            *app.state::<BridgeSessionToken>().0.lock().unwrap_or_else(|poison| poison.into_inner()) = pre_token.clone();
            let startup_app = app.handle().clone();
            thread::spawn(move || {
                let lifecycle = startup_app.state::<BridgeLifecycle>();
                let _guard = lifecycle.0.lock().unwrap_or_else(|poison| poison.into_inner());
                if APP_EXITING.load(Ordering::SeqCst) {
                    return;
                }
                let startup_result: Result<(), String> = (|| {
                    match bridge_port_state() {
                        BridgePortState::Available => {}
                        BridgePortState::LocalMediaManager => {
                            return Err("检测到另一个 Local Media Manager Bridge 正在使用端口 47831。请先退出已有程序或结束残留进程。".into());
                        }
                        BridgePortState::UnknownService => {
                            return Err("端口 47831 已被其他程序占用，Local Media Manager 无法安全启动。".into());
                        }
                    }
                    let explicit_mig = has_explicit_migration_binary();
                    if explicit_mig {
                        run_local_migration(&startup_app, &data_root)?;
                    }
                    let child = spawn_local_bridge_with_token(&startup_app, &data_root, &pre_token, !explicit_mig)?;
                    let job = startup_app.state::<BridgeJobObject>();
                    let process = startup_app.state::<BridgeProcess>();
                    job.assign(&child);
                    *process.0.lock().unwrap_or_else(|poison| poison.into_inner()) = Some(child);
                    if APP_EXITING.load(Ordering::SeqCst) {
                        let token_state = startup_app.state::<BridgeSessionToken>();
                        stop_managed_bridge(&process, Some(&token_state));
                    }
                    Ok(())
                })();
                if let Err(error) = startup_result {
                    win_splash::close();
                    append_desktop_log(&startup_app, &format!("background_bridge_startup_failed error={error}"));
                    #[cfg(windows)]
                    if !test_mode {
                        show_windows_error_dialog(
                            "启动失败 - Local Media Manager",
                            &format!("Local Media Manager 本地服务启动失败：\n\n{error}"),
                            None,
                        );
                    }
                    startup_app.exit(1);
                }
            });
            Ok(())
        })
        .build(tauri::generate_context!());

    let app = match app {
        Ok(app) => app,
        Err(error) => {
            win_splash::close();
            #[cfg(windows)]
            {
                let test_mode = std::env::var("LMM_DESKTOP_TEST_MODE").ok().as_deref() == Some("1");
                if !test_mode && !VC_RUNTIME_DIALOG_SHOWN.load(std::sync::atomic::Ordering::SeqCst) {
                    show_windows_error_dialog(
                        "启动失败 - Local Media Manager",
                        &format!("Local Media Manager 启动初始化失败：\n\n{error}"),
                        None,
                    );
                }
            }
            eprintln!("failed to build Local Media Manager: {error}");
            std::process::exit(1);
        }
    };

    app.run(|handle, event| {
        if matches!(&event, RunEvent::Exit) {
            append_desktop_log(handle, "app_exit");
        }
        if matches!(event, RunEvent::Exit | RunEvent::ExitRequested { .. }) {
            APP_EXITING.store(true, Ordering::SeqCst);
            win_splash::close();
            flush_main_window_state(handle);
            if let Some(process) = handle.try_state::<BridgeProcess>() {
                let token = handle.try_state::<BridgeSessionToken>();
                stop_managed_bridge(&process, token.as_deref());
            }
        }
    });
}

#[cfg(test)]
mod tests {
    use super::{
        ApprovedDialogPaths, ExitWatchdogState, MainWindowState, RotatingLogWriter,
        WatchdogDecision, append_desktop_log_to, bridge_migration_args, build_binary_candidates,
        check_missing_vc_dlls,
        clamp_window_state_to_monitors, classify_docker_failure, classify_docker_failure_message,
        collect_docker_install_roots,
        compute_default_window_size, decode_percent_utf8, docker_install_root_from_cli,
        decide_exit_watchdog, find_docker_cli_in_roots, find_docker_desktop_in_roots,
        is_http_ready_status,
        is_local_media_manager_health, migration_args_for_data_root, normalize_container_proxy_url,
        normalize_media_extension, parse_docker_inspect_running_status,
        parse_excluded_port_ranges, parse_reg_query_value, port_in_excluded_range, redact_docker_log_line,
        read_configured_proxy_from_env, read_port_from_env, render_local_scraper_compose,
        render_local_scraper_compose_with_ports, render_local_scraper_env,
        render_local_scraper_env_with_ports, restore_optional_file, rotate_log,
        snapshot_optional_file, validate_local_scraper_ports, choose_ports_with, PortCheck,
    };
    #[cfg(windows)]
    use super::{
        environment_failure_state, expand_player_arguments, format_reveal_argument,
        remote_player_arguments,
    };
    use std::{
        fs::{self, OpenOptions},
        path::{Path, PathBuf},
        time::{Duration, Instant},
    };
    use uuid::Uuid;

    #[test]
    fn approved_dialog_paths_block_arbitrary_read_write_and_allow_selected_paths() {
        let approved = ApprovedDialogPaths::default();
        let read_file = Path::new("C:\\Users\\Alice\\Pictures\\poster.jpg");
        let write_file = Path::new("C:\\Users\\Alice\\Downloads\\report.csv");
        let unapproved = Path::new("C:\\Windows\\System32\\drivers\\etc\\hosts");

        assert!(!approved.is_read_approved(read_file));
        assert!(!approved.is_write_approved(write_file));
        assert!(!approved.is_read_approved(unapproved));

        approved.approve_read(read_file);
        approved.approve_write(write_file);

        assert!(approved.is_read_approved(Path::new("C:/Users/Alice/Pictures/poster.jpg")));
        assert!(!approved.is_write_approved(read_file));
        assert!(approved.is_write_approved(write_file));
        assert!(!approved.is_read_approved(write_file));
        assert!(!approved.is_read_approved(unapproved));
    }

    #[cfg(windows)]
    #[test]
    fn reveal_argument_quotes_paths_containing_spaces_and_commas() {
        let arg = format_reveal_argument(Path::new("D:\\Media Library\\SONE, 001\\video 1.mp4"));
        assert_eq!(arg, "/select,\"D:\\Media Library\\SONE, 001\\video 1.mp4\"");
    }

    #[test]
    fn release_binary_candidates_exclude_debug_source_paths() {
        let res = PathBuf::from("C:\\Program Files\\LMM\\resources");
        let release = build_binary_candidates(None, Some(res.clone()), false, "bridge", "LocalMediaManager.Bridge.exe");
        assert!(release.iter().all(|p| p.starts_with(&res)));
        assert!(!release.iter().any(|p| p.to_string_lossy().contains("bin\\Debug")));

        let debug = build_binary_candidates(None, Some(res), true, "bridge", "LocalMediaManager.Bridge.exe");
        assert!(debug.iter().any(|p| p.to_string_lossy().ends_with("LocalMediaManager.Bridge.exe") && p.to_string_lossy().contains("Debug")));
    }

    #[test]
    fn media_extension_normalization_enforces_safe_dot_prefix() {
        assert_eq!(normalize_media_extension("mp4"), ".mp4");
        assert_eq!(normalize_media_extension(".MKV"), ".mkv");
        assert_eq!(normalize_media_extension("..ts"), ".ts");
        assert_eq!(normalize_media_extension(""), ".mp4");
        assert_eq!(normalize_media_extension("mp4 & calc"), ".mp4");
    }

    #[test]
    fn oversized_release_log_is_rotated_without_deleting_evidence() {
        let root: PathBuf = std::env::temp_dir().join(format!("lmm-log-test-{}", Uuid::new_v4()));
        fs::create_dir_all(&root).unwrap();
        let log = root.join("bridge.log");
        let file = OpenOptions::new().create(true).write(true).open(&log).unwrap();
        file.set_len(5 * 1024 * 1024 + 1).unwrap();

        rotate_log(&log).unwrap();

        assert!(!log.exists());
        assert!(root.join("bridge.log.1").exists());
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn desktop_log_writes_and_rotates_cleanly() {
        let root: PathBuf = std::env::temp_dir().join(format!("lmm-desktop-log-{}", Uuid::new_v4()));
        let log = root.join("runtime").join("desktop.log");

        append_desktop_log_to(&log, "desktop log first line");

        assert!(log.parent().unwrap().is_dir());
        let first = fs::read_to_string(&log).unwrap();
        assert!(first.starts_with('['));
        assert!(first.contains(" pid="));
        assert!(first.contains("desktop log first line"));

        fs::write(&log, vec![b'x'; 5 * 1024 * 1024 + 1]).unwrap();
        append_desktop_log_to(&log, "desktop log after rotation");

        let rotated = log.with_extension("log.1");
        assert!(rotated.exists());
        assert_eq!(fs::metadata(&rotated).unwrap().len(), 5 * 1024 * 1024 + 1);
        let fresh = fs::read_to_string(&log).unwrap();
        assert!(fresh.starts_with('['));
        assert!(fresh.contains("desktop log after rotation"));
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn rotating_log_writer_caps_runtime_output_and_rolls_cleanly() {
        let root: PathBuf = std::env::temp_dir().join(format!("lmm-bridge-rolling-{}", Uuid::new_v4()));
        let log = root.join("logs").join("bridge.log");
        let rotated = log.with_extension("log.1");
        let mut writer = RotatingLogWriter::new(log.clone(), 100);

        for index in 0..8 {
            let chunk = format!("line-{index:02}-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\n");
            writer.write_chunk(chunk.as_bytes()).unwrap();
        }
        drop(writer);

        assert!(log.exists());
        assert!(rotated.exists());
        let active_len = fs::metadata(&log).unwrap().len();
        let rotated_len = fs::metadata(&rotated).unwrap().len();
        assert!(active_len > 0 && active_len <= 100, "active_len={active_len}");
        assert!(rotated_len > 0 && rotated_len <= 100, "rotated_len={rotated_len}");
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn exit_watchdog_forces_exit_before_frontend_ready_and_on_second_attempt() {
        let now = Instant::now();
        let mut state = ExitWatchdogState::default();

        assert_eq!(
            decide_exit_watchdog(&mut state, now),
            WatchdogDecision::ForceImmediate("before_frontend_ready")
        );
        assert!(state.pending_since.is_none());

        state.frontend_ready = true;
        assert_eq!(
            decide_exit_watchdog(&mut state, now),
            WatchdogDecision::Arm(1)
        );
        assert!(state.pending_since.is_some());

        let early_second_click = now + Duration::from_millis(499);
        assert_eq!(
            decide_exit_watchdog(&mut state, early_second_click),
            WatchdogDecision::Arm(2)
        );
        let second_click = early_second_click + Duration::from_millis(500);
        assert_eq!(
            decide_exit_watchdog(&mut state, second_click),
            WatchdogDecision::ForceImmediate("second_attempt")
        );
    }

    #[test]
    fn health_probe_accepts_only_local_media_manager_identity() {
        assert!(is_local_media_manager_health(
            b"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n\r\n{\"product\":\"Local Media Manager\",\"status\":\"ok\"}"
        ));
        assert!(!is_local_media_manager_health(
            b"HTTP/1.1 200 OK\r\n\r\n{\"product\":\"Other Service\",\"status\":\"ok\"}"
        ));
        assert!(!is_local_media_manager_health(
            b"HTTP/1.1 503 Service Unavailable\r\n\r\n{\"product\":\"Local Media Manager\",\"status\":\"ok\"}"
        ));
    }

    #[test]
    fn percent_decoding_preserves_utf8_windows_paths() {
        let decoded = decode_percent_utf8("C%3A%5CUsers%5C%E5%AF%BC%E5%87%BA%20report.csv").unwrap();
        assert_eq!(decoded, "C:\\Users\\导出 report.csv");
    }

    #[cfg(windows)]
    #[test]
    fn associated_player_command_keeps_local_arguments_but_drops_local_origin_for_remote_urls() {
        let url = "https://192.168.3.17:47931/api/videos/1/stream?ticket=example";
        let template = ["/play", "%1", "/sopenfrom", "WndExplr", "/sstartfrom", "LocalFile"].map(str::to_string);
        assert_eq!(expand_player_arguments(&template, url, true), ["/play", url]);
        let file = "C:\\media\\probe.mp4";
        assert_eq!(
            expand_player_arguments(&template, file, false),
            ["/play", file, "/sopenfrom", "WndExplr", "/sstartfrom", "LocalFile"]
        );
    }

    #[cfg(windows)]
    #[test]
    fn remote_player_arguments_wrap_xmp_in_thunder_scheme_and_pass_relay_url_to_standard_players() {
        let relay_url = "http://127.0.0.1:9/stream/0123456789abcdef0123456789abcdef/lmm-01234567.mp4";
        let xmp_args = remote_player_arguments(
            Path::new(r"D:\软件\迅雷影音\Xmp\Program\Xmp.exe"),
            ".mp4",
            relay_url,
            true,
        );
        assert_eq!(xmp_args, vec![super::playback_relay::encode_thunder_url(relay_url)]);

        let wmp_args = remote_player_arguments(
            Path::new(r"C:\Program Files\Windows Media Player\wmplayer.exe"),
            ".mp4",
            relay_url,
            false,
        );
        assert_eq!(wmp_args, vec![relay_url.to_string()]);

        let pot_args = remote_player_arguments(
            Path::new(r"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe"),
            ".mp4",
            relay_url,
            false,
        );
        assert_eq!(pot_args, vec![relay_url.to_string()]);
    }

    #[test]
    fn migration_args_select_init_for_missing_or_empty_db_and_upgrade_for_existing_db() {
        let root: PathBuf = std::env::temp_dir().join(format!("lmm-mig-args-{}", Uuid::new_v4()));
        fs::create_dir_all(root.join("data")).unwrap();

        assert_eq!(migration_args_for_data_root(&root), ["init"]);

        let db = root.join("data").join("LocalMediaManager.db");
        OpenOptions::new().create(true).write(true).open(&db).unwrap();
        assert_eq!(migration_args_for_data_root(&root), ["init"]);

        fs::write(&db, b"SQLite format 3\0").unwrap();
        assert_eq!(
            migration_args_for_data_root(&root),
            ["upgrade", "--confirm", "--skip-backup-when-up-to-date"]
        );

        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn bridge_migration_args_prepend_flag_for_init_and_upgrade() {
        let root: PathBuf = std::env::temp_dir().join(format!("lmm-bridge-mig-args-{}", Uuid::new_v4()));
        fs::create_dir_all(root.join("data")).unwrap();

        assert_eq!(bridge_migration_args(&root), vec!["--migration", "init"]);

        let db = root.join("data").join("LocalMediaManager.db");
        OpenOptions::new().create(true).write(true).open(&db).unwrap();
        assert_eq!(bridge_migration_args(&root), vec!["--migration", "init"]);

        fs::write(&db, b"SQLite format 3\0").unwrap();
        assert_eq!(
            bridge_migration_args(&root),
            vec!["--migration", "upgrade", "--confirm", "--skip-backup-when-up-to-date"]
        );

        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn missing_vc_dll_check_reports_only_absent_required_libraries() {
        let root: PathBuf = std::env::temp_dir().join(format!("lmm-vc-test-{}", Uuid::new_v4()));
        fs::create_dir_all(&root).unwrap();
        assert_eq!(
            check_missing_vc_dlls(&root),
            vec!["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll"]
        );
        fs::write(root.join("vcruntime140.dll"), b"mz").unwrap();
        fs::write(root.join("msvcp140.dll"), b"mz").unwrap();
        assert_eq!(check_missing_vc_dlls(&root), vec!["vcruntime140_1.dll"]);
        fs::write(root.join("vcruntime140_1.dll"), b"mz").unwrap();
        assert!(check_missing_vc_dlls(&root).is_empty());
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn container_proxy_url_normalizes_loopback_and_rejects_socks5() {
        assert_eq!(normalize_container_proxy_url("   ").unwrap(), None);
        assert_eq!(
            normalize_container_proxy_url("http://127.0.0.1:7890").unwrap().as_deref(),
            Some("http://host.docker.internal:7890")
        );
        assert_eq!(
            normalize_container_proxy_url("HTTPS://localhost:7891/").unwrap().as_deref(),
            Some("https://host.docker.internal:7891/")
        );
        assert_eq!(
            normalize_container_proxy_url("http://192.168.1.50:7890").unwrap().as_deref(),
            Some("http://192.168.1.50:7890")
        );
        assert!(normalize_container_proxy_url("socks5://127.0.0.1:7890").is_err());
        assert!(normalize_container_proxy_url("127.0.0.1:7890").is_err());
    }

    #[test]
    fn scraper_compose_and_env_rendering_include_amane_metatube_and_proxy() {
        let compose = render_local_scraper_compose();
        assert!(compose.contains("ghcr.io/sqzw-x/amane:latest"));
        assert!(compose.contains("ghcr.io/metatube-community/metatube-server:latest"));
        assert!(!compose.contains("javinizer"));
        assert!(compose.contains("127.0.0.1:18086:8000"));
        assert!(compose.contains("127.0.0.1:8080:8080"));
        assert!(compose.contains("lmm.managed: \"true\""));
        assert!(compose.contains("host.docker.internal:host-gateway"));
        assert!(compose.contains("healthcheck:"));

        let env = render_local_scraper_env(Some("http://host.docker.internal:7890"));
        assert_eq!(env, "SCRAPER_PROXY=http://host.docker.internal:7890\n");
        assert_eq!(
            read_configured_proxy_from_env(&env),
            "http://host.docker.internal:7890"
        );
        assert_eq!(read_configured_proxy_from_env("SCRAPER_PROXY=\n"), "");
    }

    #[cfg(windows)]
    #[test]
    fn docker_desktop_executable_lookup_finds_installed_binary() {
        let root: PathBuf = std::env::temp_dir().join(format!("lmm-docker-bin-{}", Uuid::new_v4()));
        let pf = root.join("Program Files");
        let exe = pf.join("Docker").join("Docker").join("Docker Desktop.exe");
        fs::create_dir_all(exe.parent().unwrap()).unwrap();
        fs::write(&exe, b"mz").unwrap();

        let candidates = super::docker_desktop_candidates(
            Some(pf.to_string_lossy().as_ref()),
            None,
            None,
        );
        assert_eq!(super::find_docker_desktop_executable_in(&candidates), Some(exe));

        let empty_candidates = super::docker_desktop_candidates(
            Some(root.join("Missing").to_string_lossy().as_ref()),
            None,
            None,
        );
        assert_eq!(super::find_docker_desktop_executable_in(&empty_candidates), None);
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn docker_inspect_running_status_parses_states() {
        assert_eq!(
            parse_docker_inspect_running_status("true|running"),
            (true, true, "running".to_string())
        );
        assert_eq!(
            parse_docker_inspect_running_status("false|exited"),
            (true, false, "exited".to_string())
        );
        assert_eq!(
            parse_docker_inspect_running_status(""),
            (false, false, "未创建".to_string())
        );
    }

    #[test]
    fn scraper_port_validation_and_custom_port_rendering_work_and_keep_legacy_env_compat() {
        assert_eq!(
            validate_local_scraper_ports(None, None).unwrap(),
            (18086, 8080)
        );
        assert_eq!(
            validate_local_scraper_ports(Some(28086), Some(28080)).unwrap(),
            (28086, 28080)
        );
        assert!(validate_local_scraper_ports(Some(80), Some(8080)).is_err());
        assert!(validate_local_scraper_ports(Some(18086), Some(443)).is_err());
        assert!(validate_local_scraper_ports(Some(18086), Some(18086)).is_err());

        let compose = render_local_scraper_compose_with_ports(28086, 28080);
        assert!(compose.contains("\"127.0.0.1:28086:8000\""));
        assert!(compose.contains("\"127.0.0.1:28080:8080\""));
        assert!(!compose.contains("lmm-javinizer"));
        assert!(compose.contains("lmm.managed: \"true\""));
        assert!(compose.contains("host.docker.internal:host-gateway"));
        assert!(compose.contains("healthcheck:"));

        let env = render_local_scraper_env_with_ports(
            Some("http://host.docker.internal:7890"),
            28086,
            28080,
        );
        assert_eq!(read_port_from_env(&env, "AMANE_PORT", 18086), 28086);
        assert_eq!(read_port_from_env(&env, "METATUBE_PORT", 8080), 28080);
        assert!(!env.contains("JAVINIZER_PORT"));
        assert_eq!(
            read_configured_proxy_from_env(&env),
            "http://host.docker.internal:7890"
        );
        // Legacy .env without port variables still falls back cleanly.
        assert_eq!(read_port_from_env("SCRAPER_PROXY=\n", "AMANE_PORT", 18086), 18086);
        assert_eq!(
            read_port_from_env("SCRAPER_PROXY=\nAMANE_PORT=80\n", "AMANE_PORT", 18086),
            18086
        );
    }

    #[test]
    fn http_ready_status_accepts_sub_500_responses_and_rejects_server_errors() {
        assert!(is_http_ready_status(b"HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n"));
        assert!(is_http_ready_status(b"HTTP/1.1 404 Not Found\r\n\r\n"));
        assert!(!is_http_ready_status(b"HTTP/1.1 502 Bad Gateway\r\n\r\n"));
        assert!(!is_http_ready_status(b"HTTP/1.1 503 Service Unavailable\r\n\r\n"));
        assert!(!is_http_ready_status(b"NOT_HTTP"));
        assert!(!is_http_ready_status(b""));
    }

    #[test]
    fn registry_and_custom_docker_install_root_discovery_finds_custom_paths() {
        let reg_stdout = concat!(
            "\r\n",
            "HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Docker Desktop\r\n",
            "    InstallLocationExtra    REG_SZ    C:\\WrongPath\r\n",
            "    InstallLocation    REG_SZ    E:\\Docker\\Docker Desktop Custom\r\n",
        );
        assert_eq!(
            parse_reg_query_value(reg_stdout, "InstallLocation").as_deref(),
            Some("E:\\Docker\\Docker Desktop Custom")
        );
        assert_eq!(parse_reg_query_value(reg_stdout, "Missing"), None);

        let root: PathBuf = std::env::temp_dir().join(format!("lmm-custom-docker-{}", Uuid::new_v4()));
        let custom_install = root.join("DockerDesktop");
        let desktop_exe = custom_install.join("Docker Desktop.exe");
        let cli_exe = custom_install.join("resources").join("bin").join("docker.exe");
        fs::create_dir_all(cli_exe.parent().unwrap()).unwrap();
        fs::write(&desktop_exe, b"mz").unwrap();
        fs::write(&cli_exe, b"mz").unwrap();

        assert_eq!(docker_install_root_from_cli(&cli_exe), Some(custom_install.clone()));
        let roots = collect_docker_install_roots(
            Some(&cli_exe),
            &[custom_install.to_string_lossy().to_string()],
            Some("C:\\Program Files"),
            None,
            None,
        );
        assert_eq!(find_docker_desktop_in_roots(&roots), Some(desktop_exe));
        assert_eq!(find_docker_cli_in_roots(&roots), Some(cli_exe));
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn docker_failure_classification_highlights_conflicts_ports_and_network_timeouts() {
        let name_conflict = classify_docker_failure_message(
            "启动刮削容器失败",
            "Error response from daemon: Conflict. The container name \"/lmm-amane\" is already in use by container abc.",
            1,
        );
        assert!(name_conflict.contains("同名容器"));

        let port_busy = classify_docker_failure_message(
            "启动刮削容器失败",
            "Bind for 127.0.0.1:8080 failed: port is already allocated",
            1,
        );
        assert!(port_busy.contains("端口 8080"));
        assert!(port_busy.contains("已被其他程序占用"));
        assert!(!port_busy.contains("请在上方修改"));

        let pull_timeout = classify_docker_failure_message(
            "启动刮削容器失败",
            "Head \"https://ghcr.io/v2/sqzw-x/amane/manifests/latest\": dial tcp 1.2.3.4:443: i/o timeout",
            1,
        );
        assert!(pull_timeout.contains("镜像拉取失败"));
        assert!(pull_timeout.contains("离线镜像"));

        let permission = classify_docker_failure_message(
            "启动刮削容器失败",
            "error during connect: open //./pipe/dockerDesktopLinuxEngine: Access is denied.",
            1,
        );
        assert!(permission.contains("WSL2") || permission.contains("权限"));

        let stopped = classify_docker_failure(
            "启动刮削容器失败",
            "failed to connect to the docker API at npipe:////./pipe/dockerDesktopLinuxEngine; check if the path is correct and if the daemon is running: open //./pipe/dockerDesktopLinuxEngine: The system cannot find the file specified.",
            1,
        );
        assert_eq!(stopped.kind, "daemon_stopped");
        assert!(stopped.message.contains("未启动"));

        let structured = classify_docker_failure(
            "启动刮削容器失败",
            "Bind for 127.0.0.1:18765 failed: port is already allocated",
            1,
        );
        assert_eq!(structured.kind, "port_conflict");
        assert_eq!(structured.port, Some(18765));
        assert!(!structured.hint.contains("请在上方修改"));
    }

    #[cfg(windows)]
    #[test]
    fn docker_environment_state_distinguishes_daemon_and_wsl_permission_failures() {
        let (state, _, hint) = environment_failure_state("open //./pipe/dockerDesktopLinuxEngine: Access is denied");
        assert_eq!(state, "permission_or_wsl_error");
        assert!(hint.contains("WSL2") || hint.contains("docker-users"));
        let (state, _, hint) = environment_failure_state("Cannot connect to the Docker daemon");
        assert_eq!(state, "daemon_stopped");
        assert!(hint.contains("Docker Desktop"));
        let (state, _, hint) = environment_failure_state(
            "failed to connect to the docker API at npipe:////./pipe/dockerDesktopLinuxEngine; check if the path is correct and if the daemon is running: open //./pipe/dockerDesktopLinuxEngine: The system cannot find the file specified.",
        );
        assert_eq!(state, "daemon_stopped");
        assert!(hint.contains("Docker Desktop"));
        let (state, _, _) = environment_failure_state(
            "open //./pipe/dockerDesktopLinuxEngine: 系统找不到指定的文件。",
        );
        assert_eq!(state, "daemon_stopped");
    }

    #[test]
    fn parses_windows_excluded_port_ranges_and_chooses_next_free_ports() {
        let ranges = parse_excluded_port_ranges(
            "Protocol tcp Port Exclusion Ranges\n\
             Start Port    End Port\n\
             50000       50059\n\
             18086       18096\n",
        );
        assert_eq!(ranges, vec![(18086, 18096), (50000, 50059)]);
        assert!(port_in_excluded_range(18088, &ranges));
        assert!(!port_in_excluded_range(18100, &ranges));

        let check = |port: u16| {
            if port == 18086 {
                PortCheck {
                    port,
                    status: "occupied".into(),
                    message: "占用".into(),
                }
            } else if port == 8080 {
                PortCheck {
                    port,
                    status: "reserved".into(),
                    message: "保留".into(),
                }
            } else {
                PortCheck {
                    port,
                    status: "free".into(),
                    message: "可用".into(),
                }
            }
        };
        let (ports, switched) = choose_ports_with([18086, 8080], check);
        assert_eq!(ports[0], 18186);
        assert_eq!(ports[1], 18088);
        assert_eq!(switched.len(), 2);
        assert_eq!(switched[0].service, "amane");
        assert_eq!(switched[1].service, "metatube");

        let (deduped, duplicate_switch) = choose_ports_with([18086, 18086], |port| PortCheck {
            port,
            status: "free".into(),
            message: "可用".into(),
        });
        assert_eq!(deduped[0], 18086);
        assert_ne!(deduped[0], deduped[1]);
        assert_eq!(duplicate_switch.len(), 1);
    }

    #[test]
    fn snapshot_restore_helpers_restore_or_remove_files() {
        let root = std::env::temp_dir().join(format!("lmm-rollback-{}", Uuid::new_v4()));
        fs::create_dir_all(&root).unwrap();
        let file = root.join("docker-compose.yml");
        fs::write(&file, b"old").unwrap();
        let snapshot = snapshot_optional_file(&file);
        fs::write(&file, b"new").unwrap();
        restore_optional_file(&file, &snapshot);
        assert_eq!(fs::read(&file).unwrap(), b"old");

        let missing = root.join("missing.env");
        let missing_snapshot = snapshot_optional_file(&missing);
        fs::write(&missing, b"created").unwrap();
        restore_optional_file(&missing, &missing_snapshot);
        assert!(!missing.exists());
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn docker_log_redaction_masks_tokens_and_passwords() {
        let line = redact_docker_log_line("token=abc123 password: hunter2 Authorization: Bearer xyz Cookie: javinizer_session=sess999; Path=/");
        assert!(!line.contains("abc123"));
        assert!(!line.contains("hunter2"));
        assert!(!line.contains("sess999"));
        assert!(line.contains("<redacted>"));
    }

    #[test]
    fn legacy_javinizer_cleanup_migrates_compose_env_and_data_while_preserving_amane_metatube() {
        let root = std::env::temp_dir().join(format!("lmm-legacy-jv-{}", Uuid::new_v4()));
        fs::create_dir_all(root.join("amane-data")).unwrap();
        fs::create_dir_all(root.join("metatube-data")).unwrap();
        fs::create_dir_all(root.join("javinizer-data")).unwrap();
        fs::write(root.join("amane-data").join("token"), "keep-me").unwrap();
        fs::write(root.join("javinizer-data").join("javinizer.db"), "old").unwrap();
        fs::write(
            root.join("docker-compose.yml"),
            "services:\n  amane:\n    container_name: lmm-amane\n  javinizer:\n    container_name: lmm-javinizer\n",
        )
        .unwrap();
        fs::write(
            root.join(".env"),
            "SCRAPER_PROXY=http://host.docker.internal:47839\nAMANE_PORT=28086\nMETATUBE_PORT=28080\nJAVINIZER_PORT=28765\n",
        )
        .unwrap();

        assert!(crate::cleanup_legacy_javinizer_in_stack(&root, false));
        let compose = fs::read_to_string(root.join("docker-compose.yml")).unwrap();
        assert!(compose.contains("\"127.0.0.1:28086:8000\""));
        assert!(compose.contains("\"127.0.0.1:28080:8080\""));
        assert!(!compose.contains("javinizer"));
        let env = fs::read_to_string(root.join(".env")).unwrap();
        assert!(env.contains("AMANE_PORT=28086"));
        assert!(env.contains("METATUBE_PORT=28080"));
        assert!(!env.contains("JAVINIZER_PORT"));
        assert!(!root.join("javinizer-data").exists());
        assert_eq!(fs::read_to_string(root.join("amane-data").join("token")).unwrap(), "keep-me");
        // Second pass is an idempotent no-op.
        assert!(!crate::cleanup_legacy_javinizer_in_stack(&root, false));
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn scraper_compose_and_env_include_dollar_escaping_and_image_failure_detection() {
        let env = render_local_scraper_env_with_ports(Some("http://u:p$ss@127.0.0.1:7890"), 18086, 8080);
        assert!(env.contains("p$$ss"));
        assert_eq!(read_configured_proxy_from_env(&env), "http://u:p$ss@127.0.0.1:7890");

        let pull_fail = classify_docker_failure(
            "拉取最新镜像失败",
            "Error response from daemon: failed to resolve reference ghcr.io/metatube-community/metatube-server:latest: context deadline exceeded",
            1,
        );
        assert_eq!(pull_fail.kind, "image_pull_failed");
        assert!(pull_fail.message.contains("MetaTube"));
        assert!(pull_fail.hint.contains("允许局域网连接"));
        assert!(pull_fail.hint.contains("导入离线镜像"));
    }

    #[test]
    fn compute_default_window_size_scales_cleanly_across_resolutions_and_dpi() {
        // 1920x1040 @ 100% DPI -> capped comfortable widescreen ~1520x894
        assert_eq!(compute_default_window_size(1920.0, 1040.0), (1520.0, 894.0));
        // 2560x1400 @ 100% DPI -> capped cleanly at 1520x940
        assert_eq!(compute_default_window_size(2560.0, 1400.0), (1520.0, 940.0));
        // 1920x1040 @ 125% DPI (1536x832 logical)
        assert_eq!(compute_default_window_size(1536.0, 832.0), (1290.0, 716.0));
        // 1920x1040 @ 150% DPI (1280x693 logical)
        assert_eq!(compute_default_window_size(1280.0, 693.0), (1075.0, 600.0));
        // 1366x728 @ 100% DPI
        let (w_hd, h_hd) = compute_default_window_size(1366.0, 728.0);
        assert!(w_hd >= 900.0 && w_hd <= 1366.0 * 0.94);
        assert!(h_hd >= 600.0 && h_hd <= 728.0 * 0.92);
    }

    #[test]
    fn clamp_window_state_keeps_offscreen_window_visible_on_monitor() {
        let monitors = [(0.0, 0.0, 1536.0, 832.0)];
        let offscreen = MainWindowState {
            width: 1900.0,
            height: 1100.0,
            x: Some(-500.0),
            y: Some(2000.0),
            maximized: false,
            ..Default::default()
        };
        let clamped = clamp_window_state_to_monitors(&offscreen, &monitors);
        assert!(clamped.width <= (1536.0_f64 * 0.98).round());
        assert!(clamped.height <= (832.0_f64 * 0.98).round());
        assert!(clamped.x.unwrap() >= 0.0 && clamped.x.unwrap() + clamped.width <= 1536.0);
        assert!(clamped.y.unwrap() >= 0.0 && clamped.y.unwrap() + clamped.height <= 832.0);
    }

    #[test]
    fn clamp_window_state_preserves_maximized_and_valid_multi_monitor_bounds() {
        let monitors = [(0.0, 0.0, 1920.0, 1040.0), (1920.0, 0.0, 1440.0, 860.0)];
        let saved = MainWindowState {
            width: 1280.0,
            height: 760.0,
            x: Some(1980.0),
            y: Some(40.0),
            maximized: true,
            ..Default::default()
        };
        let clamped = clamp_window_state_to_monitors(&saved, &monitors);
        assert_eq!(clamped.width, 1280.0);
        assert_eq!(clamped.height, 760.0);
        assert_eq!(clamped.x, Some(1980.0));
        assert_eq!(clamped.y, Some(40.0));
        assert!(clamped.maximized);
    }

    #[test]
    fn clamp_physical_window_geometry_handles_negative_and_mixed_dpi_monitors() {
        let monitors = [
            crate::PhysicalMonitorWorkArea { x: 0, y: 0, width: 2560, height: 1400, scale: 1.0 },
            crate::PhysicalMonitorWorkArea { x: -2560, y: 0, width: 2560, height: 1400, scale: 1.25 },
        ];
        let saved = MainWindowState {
            width: 1400.0,
            height: 900.0,
            maximized: false,
            physical_x: Some(-2400),
            physical_y: Some(60),
            scale_factor: Some(1.25),
            ..Default::default()
        };
        let (px, py, pw, ph) = crate::clamp_physical_window_geometry(&saved, &monitors).expect("clamped");
        assert_eq!(px, -2400);
        assert_eq!(py, 60);
        assert_eq!(pw, 1750);
        assert_eq!(ph, 1125);
    }

    #[test]
    fn validate_http_url_accepts_lan_http_and_rejects_bad_schemes() {
        assert!(crate::validate_http_url("http://192.168.10.21:18086/").is_ok());
        assert!(crate::validate_http_url("https://amane.local/app").is_ok());
        assert!(crate::validate_http_url("ftp://192.168.10.21").is_err());
        assert!(crate::validate_http_url("javascript:alert(1)").is_err());
        assert!(crate::validate_http_url("http://user:pass@192.168.10.21:18086/").is_err());
    }

    #[test]
    fn build_amane_autologin_script_escapes_token_safely_and_skips_empty() {
        assert!(crate::build_amane_autologin_script("   ").is_empty());
        let script = crate::build_amane_autologin_script("abc\"def\\ghi");
        assert!(script.contains("__lmm_amane_autologin"));
        assert!(script.contains("XMLHttpRequest"));
        assert!(script.contains("/api/system/desktop"));
        assert!(script.contains("\"abc\\\"def\\\\ghi\""));
    }

    #[test]
    fn ghcr_mirror_rewrite_handles_official_and_non_ghcr_images() {
        assert_eq!(
            crate::rewrite_ghcr_mirror_image("ghcr.io/metatube-community/metatube-server:latest", "ghcr.nju.edu.cn"),
            Some("ghcr.nju.edu.cn/metatube-community/metatube-server:latest".to_string())
        );
        assert_eq!(
            crate::rewrite_ghcr_mirror_image("ghcr.io/sqzw-x/amane:latest", "ghcr.m.daocloud.io/"),
            Some("ghcr.m.daocloud.io/sqzw-x/amane:latest".to_string())
        );
        assert_eq!(
            crate::rewrite_ghcr_mirror_image("docker.io/library/nginx:latest", "ghcr.nju.edu.cn"),
            None
        );
        assert_eq!(crate::rewrite_ghcr_mirror_image("ghcr.io/", "ghcr.nju.edu.cn"), None);
    }

    #[test]
    fn merge_webview2_proxy_bypass_args_preserves_existing_and_avoids_duplicates() {
        assert_eq!(
            crate::merge_webview2_proxy_bypass_args(None),
            "--proxy-bypass-list=127.0.0.1;localhost;[::1];<local>"
        );
        assert_eq!(
            crate::merge_webview2_proxy_bypass_args(Some("--disable-gpu")),
            "--disable-gpu --proxy-bypass-list=127.0.0.1;localhost;[::1];<local>"
        );
        assert_eq!(
            crate::merge_webview2_proxy_bypass_args(Some("--proxy-bypass-list=127.0.0.1")),
            "--proxy-bypass-list=127.0.0.1"
        );
        assert_eq!(
            crate::merge_webview2_proxy_bypass_args(Some("--no-proxy-server")),
            "--no-proxy-server"
        );
    }

    #[test]
    fn detect_portable_root_requires_flag_file_or_env() {
        let root = std::env::temp_dir().join(format!("lmm-portable-test-{}", Uuid::new_v4()));
        fs::create_dir_all(&root).unwrap();
        let fake_exe = root.join("Local Media Manager.exe");
        assert_eq!(crate::detect_portable_root_from_exe(Some(&fake_exe), false), None);
        assert_eq!(crate::detect_portable_root_from_exe(Some(&fake_exe), true), Some(root.clone()));

        fs::write(root.join("portable.flag"), b"portable").unwrap();
        assert_eq!(crate::detect_portable_root_from_exe(Some(&fake_exe), false), Some(root.clone()));
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn protected_windows_directory_blocks_program_files_and_allows_user_drives() {
        let roots = ["C:\\Program Files", "C:\\Program Files (x86)", "C:\\Windows"];
        assert!(crate::is_protected_windows_directory_with_roots(
            Path::new("C:\\Program Files\\Local Media Manager"),
            &roots
        ));
        assert!(crate::is_protected_windows_directory_with_roots(
            Path::new("c:/program files (x86)/lmm"),
            &roots
        ));
        assert!(!crate::is_protected_windows_directory_with_roots(
            Path::new("C:\\Program Files Portable\\LMM"),
            &roots
        ));
        assert!(!crate::is_protected_windows_directory_with_roots(
            Path::new("D:\\Tools\\LocalMediaManager"),
            &roots
        ));
    }

    #[test]
    fn validate_portable_root_writable_creates_portable_data_dir() {
        let root = std::env::temp_dir().join(format!("lmm-portable-write-{}", Uuid::new_v4()));
        fs::create_dir_all(&root).unwrap();
        let data_dir = crate::validate_portable_root_writable(&root).unwrap();
        assert_eq!(data_dir, root.join(crate::PORTABLE_DATA_DIR_NAME));
        assert!(data_dir.is_dir());
        let _ = fs::remove_dir_all(&root);
    }
}
