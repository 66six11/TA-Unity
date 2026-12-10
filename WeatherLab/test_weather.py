"""Run with Python, NumPy and Pillow. Outputs a map/oblique comparison GIF."""
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw


def grid(size):
    rows, cols = np.indices((size, size), dtype=np.float32)
    return (cols + .5) / size, (rows + .5) / size


def sample(field, east, north):
    size = field.shape[0]
    col, row = east * size - .5, north * size - .5
    left, lower = np.floor(col).astype(int), np.floor(row).astype(int)
    frac, rise = col - left, row - lower
    return ((1-rise)*((1-frac)*field[lower%size,left%size]+frac*field[lower%size,(left+1)%size])
            +rise*((1-frac)*field[(lower+1)%size,left%size]+frac*field[(lower+1)%size,(left+1)%size]))


def radius(east, north, center):
    return np.hypot(east-center[0], north-center[1])


def frame(coverage, step):
    rows, cols = np.indices((240, 360))
    right, up = (cols-179.5)/360, (119.5-rows)/360
    angle = np.deg2rad(46)
    sin, cos = np.sin(angle), np.cos(angle)
    slope = (cos+up*sin)/(sin-up*cos)
    base_y = .5-.8*cos/sin
    color = np.zeros((240,360,3)) + [.08,.20,.27]
    for height in np.linspace(.002,.115,44):
        north = base_y+(.8-height)*slope
        east = .5+right*(.8-height)/(sin-up*cos)
        cover = sample(coverage,east,north)
        radial = radius(east,north,(.55,.53))
        tower = np.exp(-(radial/.073)**2)
        cap = np.exp(-(((east-.60)/.115)**2+((north-.53)/.055)**2)*1.5)
        grain = .5+.5*np.sin(154*east+height*84-step*.09+2*np.sin(74*north))*np.sin(129*north-height*110)
        top = .005+.036*cover+.059*tower+.008*grain
        body = np.clip((top-height)*220,0,1)*cover
        crown = cap*np.exp(-((height-.084)/.009)**2)
        alpha = 1-np.exp(-.42*(body+crown))
        light = np.clip(.43+.55*np.exp(-np.maximum(top-height,0)*90)+.10*(grain-.5),0,1)
        color = color*(1-alpha[...,None])+alpha[...,None]*light[...,None]*np.array([.96,.97,1])
    map_view = Image.fromarray(np.uint8(coverage[::-1]*225+15)).resize((240,240)).convert("RGB")
    canvas = Image.new("RGB",(600,266),(18,27,37))
    canvas.paste(map_view,(0,26))
    canvas.paste(Image.fromarray(np.uint8(color*255)),(240,26))
    ImageDraw.Draw(canvas).text((8,6),f"Weather map | step {step:03}                 Perspective | 46 degrees",fill="white")
    return canvas


def main():
    east,north = grid(128)
    full_x,full_y = grid(1024)
    clear = radius(east,north,(.34,.47))
    thick = radius(east,north,(.73,.58))
    swirl = np.exp(-(radius(east,north,(.55,.53))/.14)**2)
    target_x = .0025-(north-.53)*.13*swirl
    target_y = (east-.55)*.13*swirl
    vel_x,vel_y = target_x.copy(),target_y.copy()
    freq_x,freq_y = np.meshgrid(np.fft.fftfreq(128),np.fft.fftfreq(128))
    freq_x[:,64]=0
    freq_y[64,:]=0
    norm = freq_x**2+freq_y**2
    amount = .43+.25*np.sin(16*east+3*np.sin(8*north))+.13*np.cos(24*north)
    frames = []
    for step in range(81):
        prev_x,prev_y = east-vel_x,north-vel_y
        spec_x = np.fft.fft2(.95*sample(vel_x,prev_x,prev_y)+.05*target_x)
        spec_y = np.fft.fft2(.95*sample(vel_y,prev_x,prev_y)+.05*target_y)
        pressure = (freq_x*spec_x+freq_y*spec_y)/np.where(norm>0,norm,1)
        vel_x = np.fft.ifft2(spec_x-freq_x*pressure).real
        vel_y = np.fft.ifft2(spec_y-freq_y*pressure).real
        amount = sample(amount,east-vel_x,north-vel_y)
        amount += .17*np.exp(-(thick/.09)**4)*(1-amount)
        amount *= 1-.24*np.exp(-(clear/.075)**4)
        if step%8==0:
            detail = .07*np.sin(full_x*147-step*.27+2*np.cos(full_y*53))*np.sin(full_y*123)
            coverage = np.clip(sample(amount,full_x,full_y)+detail,0,1)
            frames.append(frame(coverage,step))
    clear_mean = coverage[radius(full_x,full_y,(.34,.47))<.04].mean()
    thick_mean = coverage[radius(full_x,full_y,(.73,.58))<.04].mean()
    assert clear_mean<.1 and thick_mean>.9
    output = Path(__file__).parent
    frames[-1].save(output/'comparison.png')
    frames[0].save(output/'simulation.gif',save_all=True,append_images=frames[1:],duration=220,loop=0)
    print(f"128x128 -> {coverage.shape}; clear={clear_mean:.3f}, thick={thick_mean:.3f}")


if __name__ == "__main__":
    main()
