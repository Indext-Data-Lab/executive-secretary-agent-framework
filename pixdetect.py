import tkinter as tk
from tkinter import messagebox
import ctypes
import urllib.request
from urllib.error import URLError, HTTPError


class PixelChecker:
    def __init__(self):
        try:
            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            pass

        self.root = tk.Tk()
        self.root.title("Stealth Calibrator")
        self.root.attributes("-topmost", True)
        self.root.geometry("360x360+50+50")
        self.root.resizable(False, False)

        LOGPIXELSX = 88
        hdc = ctypes.windll.user32.GetDC(0)
        dpi = ctypes.windll.gdi32.GetDeviceCaps(hdc, LOGPIXELSX)
        ctypes.windll.user32.ReleaseDC(0, hdc)
        self.scale_factor = dpi / 96.0

        self.label_info = tk.Label(self.root, text=f"Detected Scale: {int(self.scale_factor*100)}%", fg="gray")
        self.label_info.pack()

        self.label_scaled = tk.Label(self.root, text="Scaled (Windows): X=0, Y=0", font=("Arial", 10, "bold"), fg="blue")
        self.label_scaled.pack(pady=5)

        self.label_raw = tk.Label(self.root, text="Raw (Physical): X=0, Y=0", font=("Arial", 10), fg="darkgreen")
        self.label_raw.pack(pady=5)

        tk.Frame(self.root, height=2, bd=1, relief="sunken").pack(fill="x", padx=10, pady=5)

        frame_input = tk.Frame(self.root)
        frame_input.pack(pady=5)
        tk.Label(frame_input, text="Input X:").grid(row=0, column=0)
        self.ent_x = tk.Entry(frame_input, width=10)
        self.ent_x.grid(row=0, column=1, padx=5)
        tk.Label(frame_input, text="Input Y:").grid(row=1, column=0)
        self.ent_y = tk.Entry(frame_input, width=10)
        self.ent_y.grid(row=1, column=1, padx=5)

        tk.Button(self.root, text="🎯 Показать обе цели", command=self.show_pixels, bg="#f0f0f0").pack(pady=5)

        row_dom = tk.Frame(self.root)
        row_dom.pack(pady=5)
        tk.Button(row_dom, text="📐 Overlay from /list", command=self.show_dom_overlay, bg="#e0f7ff").pack(side="left", padx=(0, 6))
        tk.Button(row_dom, text="🧹 Очистить оверлей", command=self.clear_dom_overlay, bg="#ffe0e0").pack(side="left")
        tk.Label(self.root, text="Red = Physical (Raw)\nBlue = Windows (Scaled)\nGreen = v:1 (center in view), Red = v:0 (center outside viewport)", font=("Arial", 8), fg="gray").pack()

        self.markers = []

        self.overlay = None
        self.overlay_canvas = None
        self.overlay_items = {}
        self.overlay_label = None

        self.update_cursor_info()
        self.root.mainloop()

    def get_raw_mouse_pos(self):
        class POINT(ctypes.Structure):
            _fields_ = [("x", ctypes.c_long), ("y", ctypes.c_long)]
        pt = POINT()
        ctypes.windll.user32.GetCursorPos(ctypes.byref(pt))
        return pt.x, pt.y

    def update_cursor_info(self):
        raw_x, raw_y = self.get_raw_mouse_pos()
        scaled_x = int(raw_x / self.scale_factor)
        scaled_y = int(raw_y / self.scale_factor)

        self.label_raw.config(text=f"Raw (Physical): X={raw_x}, Y={raw_y}")
        self.label_scaled.config(text=f"Scaled (Windows): X={scaled_x}, Y={scaled_y}")
        self.root.after(50, self.update_cursor_info)

    def create_marker(self, x, y, color):
        marker = tk.Toplevel(self.root)
        marker.overrideredirect(True)
        marker.attributes("-topmost", True)
        
        size = 15
        offset = size // 2
        
        # Позиционирование (Tkinter при SetProcessDpiAwareness(1) работает в Raw пикселях)
        marker.geometry(f"{size}x{size}+{int(x)-offset}+{int(y)-offset}")
        marker.attributes("-transparentcolor", "white")
        
        canvas = tk.Canvas(marker, width=size, height=size, highlightthickness=0, bg="white")
        canvas.pack()
        
        # Рисуем перекрестие
        canvas.create_oval(2, 2, size-2, size-2, outline=color, width=2)
        canvas.create_line(offset, 0, offset, size, fill=color, width=1)
        canvas.create_line(0, offset, size, offset, fill=color, width=1)
        
        return marker

    def show_pixels(self):
        try:
            # Юзер вводит координаты, которые выдает ИИ (обычно Scaled из DOM)
            input_x = float(self.ent_x.get())
            input_y = float(self.ent_y.get())
        except ValueError: return

        # Удаляем старые маркеры
        for m in self.markers: m.destroy()
        self.markers = []

        # 1. Считаем физическую позицию (как если бы это был Scaled вход)
        # Если ИИ дал 100, а масштаб 150%, клик должен уйти в 150
        raw_target_x = input_x * self.scale_factor
        raw_target_y = input_y * self.scale_factor

        # Создаем маркеры
        # КРАСНЫЙ: Куда реально нажмет скрипт (Physical)
        self.markers.append(self.create_marker(raw_target_x, raw_target_y, "red"))
        
        # СИНИЙ: Где Windows "думает" находится эта точка (Scaled)
        # Если масштаб > 100%, синяя метка будет ближе к углу экрана, чем красная
        self.markers.append(self.create_marker(input_x, input_y, "blue"))

    # ----- DOM overlay from /list -------------------------------------------------

    def fetch_dom_elements(self, url="http://localhost:5050/list"):
        try:
            with urllib.request.urlopen(url, timeout=5) as resp:
                text = resp.read().decode("utf-8", errors="ignore")
        except (URLError, HTTPError) as e:
            messagebox.showerror("Error", f"Failed to GET /list: {e}")
            return []
        except Exception as e:
            messagebox.showerror("Error", f"Unexpected error: {e}")
            return []

        elements = []
        for raw_line in text.splitlines():
            line = raw_line.strip()
            if not line or line.startswith("---") or line.startswith("==="):
                continue
            if line.startswith("CURRENT_") or line.startswith("LEGEND:"):
                continue

            parts = line.split("|")
            if len(parts) < 3:
                continue

            header = parts[0]
            if ":" not in header:
                continue
            kind, name = header.split(":", 1)
            if not name:
                name = "[Unnamed]"

            coord_index = 1
            if parts[1].startswith("value:"):
                if len(parts) < 4:
                    continue
                coord_index = 2

            if coord_index + 1 >= len(parts):
                continue

            coord_part = parts[coord_index]
            size_part = parts[coord_index + 1]

            try:
                cx_str, cy_str = coord_part.split(",", 1)
                cx = int(cx_str)
                cy = int(cy_str)
            except Exception:
                continue

            # size format is "WxH"
            try:
                size_clean = size_part
                if ":" in size_clean:
                    # e.g. "size:80x20" (UIA), but DOM uses "80x20"
                    size_clean = size_clean.split(":", 1)[1]
                w_str, h_str = size_clean.split("x", 1)
                w = int(w_str)
                h = int(h_str)
            except Exception:
                continue

            if w <= 0 or h <= 0:
                continue

            visible = True
            if coord_index + 2 < len(parts):
                vp = parts[coord_index + 2].strip()
                if vp == "v:0":
                    visible = False
                elif vp == "v:1":
                    visible = True

            elements.append(
                {
                    "name": name,
                    "cx": cx,
                    "cy": cy,
                    "w": w,
                    "h": h,
                    "visible": visible,
                }
            )

        return elements

    def clear_dom_overlay(self):
        if self.overlay_label is not None:
            try:
                self.overlay_label.place_forget()
            except Exception:
                pass
        if self.overlay is not None:
            try:
                self.overlay.destroy()
            except Exception:
                pass
        self.overlay = None
        self.overlay_canvas = None
        self.overlay_items = {}

    def show_dom_overlay(self):
        dom_elements = self.fetch_dom_elements()
        if not dom_elements:
            return

        # Destroy previous overlay if any
        if self.overlay is not None:
            try:
                self.overlay.destroy()
            except Exception:
                pass

        self.overlay = tk.Toplevel(self.root)
        self.overlay.overrideredirect(True)
        self.overlay.attributes("-topmost", True)
        self.overlay.attributes("-transparentcolor", "white")

        screen_w = self.root.winfo_screenwidth()
        screen_h = self.root.winfo_screenheight()
        self.overlay.geometry(f"{screen_w}x{screen_h}+0+0")

        self.overlay_canvas = tk.Canvas(self.overlay, width=screen_w, height=screen_h, highlightthickness=0, bg="white")
        self.overlay_canvas.pack()
        self.overlay_items = {}

        for el in dom_elements:
            # /list gives scaled coordinates; convert to physical
            cx_raw = el["cx"] * self.scale_factor
            cy_raw = el["cy"] * self.scale_factor
            w_raw = el["w"] * self.scale_factor
            h_raw = el["h"] * self.scale_factor

            x0 = cx_raw - w_raw / 2.0
            y0 = cy_raw - h_raw / 2.0
            x1 = cx_raw + w_raw / 2.0
            y1 = cy_raw + h_raw / 2.0

            vis = el.get("visible", True)
            box_color = "#00ff00" if vis else "#ff0000"
            cross_color = "#ff00ff" if vis else "#ff0000"

            rect_id = self.overlay_canvas.create_rectangle(
                x0, y0, x1, y1, outline=box_color, width=2 if not vis else 1
            )

            # center crosshair
            self.overlay_canvas.create_line(
                cx_raw - 4, cy_raw, cx_raw + 4, cy_raw, fill=cross_color, width=1
            )
            self.overlay_canvas.create_line(
                cx_raw, cy_raw - 4, cx_raw, cy_raw + 4, fill=cross_color, width=1
            )

            self.overlay_items[rect_id] = {
                "name": el["name"],
                "bbox": (x0, y0, x1, y1),
            }

        if self.overlay_label is None:
            self.overlay_label = tk.Label(
                self.overlay,
                text="",
                bg="#000000",
                fg="#ffffff",
                font=("Arial", 9),
                padx=4,
                pady=2,
            )

        self.overlay_canvas.bind("<Motion>", self.on_overlay_motion)

    def on_overlay_motion(self, event):
        if self.overlay_canvas is None or self.overlay_label is None:
            return

        # Find items under cursor
        hits = self.overlay_canvas.find_overlapping(event.x, event.y, event.x, event.y)
        label_text = None
        for item_id in hits:
            if item_id in self.overlay_items:
                label_text = self.overlay_items[item_id]["name"]
                break

        if not label_text:
            self.overlay_label.place_forget()
            return

        self.overlay_label.config(text=label_text)
        # Show in corner; adjust if you prefer near cursor
        self.overlay_label.place(x=10, y=10)

if __name__ == "__main__":
    PixelChecker()