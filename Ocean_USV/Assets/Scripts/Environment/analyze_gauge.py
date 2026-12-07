import argparse
import numpy as np
from scipy.signal import welch

def analyze(path):
    rows = np.atleast_1d(np.genfromtxt(path, delimiter=",", names=True))
    if len(rows) < 100:
        raise ValueError("Too few successful samples")
    t, h = rows["read_time_s"], rows["height_m"]
    if not all(np.isfinite(rows[key]).all() for key in
               ("read_time_s", "height_m", "wind_mps", "heading_deg")):
        raise ValueError("Non-finite time, height or wind data")
    dt = np.diff(t)
    if np.any(dt <= 0) or np.max(dt) > 0.5:
        raise ValueError("Time stamps are duplicated, unordered, or have a gap over 0.5 s")
    if np.ptp(rows["wind_mps"]) or np.ptp(rows["heading_deg"]):
        raise ValueError("Wind changed during recording")
    weight = "unrecorded"
    if "gerstner_weight" in rows.dtype.names:
        weights = rows["gerstner_weight"]
        if not np.isfinite(weights).all() or np.ptp(weights):
            raise ValueError("Invalid or changing Gerstner weight during recording")
        weight = f"{weights[0]:g}"
    if t[-1] - t[0] < 60:
        raise ValueError("Record at least 60 seconds for this estimator")
    step = np.median(dt)
    uniform = np.interp(np.arange(t[0], t[-1], step), t, h)
    f, p = welch(uniform, fs=1/step, nperseg=min(len(uniform), round(60/step)))
    peak = np.argmax(p[1:]) + 1
    hs = 4 * np.std(uniform)
    if hs <= 1e-6:
        raise ValueError("Flat height record: no measurable spectral peak. Check wave input and gauge location.")
    tp = 1/f[peak]
    print(f"{path}: wind={rows['wind_mps'][0]:g} m/s, span={t[-1]-t[0]:.1f} s, "
          f"heading={rows['heading_deg'][0]:g} deg, weight={weight}, Hs={hs:.4f} m, Tp={tp:.2f} s")

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Estimate Hs and Tp from fixed Crest wave gauge CSV files.")
    parser.add_argument("paths", nargs="+")
    for path in parser.parse_args().paths:
        analyze(path)
