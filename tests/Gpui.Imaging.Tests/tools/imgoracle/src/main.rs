// Decodes an image the way GPUI does (static: DynamicImage::from_decoder + into_rgba8) or, with
// --apng, every frame of image's ApngDecoder; writes straight RGBA8 frames: "w h n" header (u32 LE)
// then per frame a u32 delay in ms (numerator*1000/denominator rounded down by Delay) and pixels.
use std::io::{Cursor, Write};
use image::{AnimationDecoder, ImageDecoder};

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let apng = args.iter().any(|a| a == "--apng");
    let files: Vec<&String> = args[1..].iter().filter(|a| !a.starts_with("--")).collect();
    let (input, output) = (files[0], files[1]);
    let bytes = std::fs::read(input).unwrap();
    let mut out = Vec::new();
    if apng {
        let dec = image::codecs::png::PngDecoder::new(Cursor::new(&bytes)).unwrap();
        let (w, h) = dec.dimensions();
        let frames: Vec<_> = dec.apng().unwrap().into_frames().collect();
        out.extend(w.to_le_bytes());
        out.extend(h.to_le_bytes());
        out.extend((frames.len() as u32).to_le_bytes());
        for f in frames {
            match f {
                Ok(f) => {
                    let (n, d) = f.delay().numer_denom_ms();
                    out.extend((n / d).to_le_bytes());
                    out.extend(f.into_buffer().into_raw());
                }
                Err(e) => { eprintln!("frame error: {e}"); out.extend(u32::MAX.to_le_bytes()); out.extend(vec![0u8; (w*h*4) as usize]); }
            }
        }
    } else {
        match image::load_from_memory(&bytes) {
            Ok(img) => {
                let rgba = img.into_rgba8();
                out.extend(rgba.width().to_le_bytes());
                out.extend(rgba.height().to_le_bytes());
                out.extend(1u32.to_le_bytes());
                out.extend(0u32.to_le_bytes());
                out.extend(rgba.into_raw());
            }
            Err(e) => { println!("error: {e}"); return; }
        }
    }
    std::fs::File::create(output).unwrap().write_all(&out).unwrap();
}
