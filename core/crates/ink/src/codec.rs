//! 采样点压成一小段文字，放进 SVG 元素的属性里。
//!
//! 坐标精确到三十二分之一个单位（不到百分之一毫米），力度到二百五十五分之一，角度到
//! 一度，都小于笔本身的误差。坐标存“差值的差值”，写字时手走得匀，多数点只要两个字节。

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD_NO_PAD;
use markio_base::{Error, Result};

use crate::Point;

const VERSION: u8 = 1;
const PLACE: f32 = 32.0;
const FORCE: f32 = 255.0;
const ANGLE: f32 = 180.0 / std::f32::consts::PI;

const HAS_FORCE: u8 = 1;
const HAS_ALTITUDE: u8 = 2;
const HAS_AZIMUTH: u8 = 4;
/// 采样间隔是均匀的，时间只记总长。
const EVEN: u8 = 8;

/// 偏离均匀间隔不超过这么多毫秒，就当成均匀的。
const SLACK: i64 = 3;

/// 一笔最多这么多点，够连着写十分钟。
const MOST_POINTS: usize = 200_000;

/// 有的设备给、有的设备不给的那几项。
type Optional = (u8, f32, fn(&Point) -> Option<f32>, fn(&mut Point, f32));
const OPTIONAL: [Optional; 3] = [
    (HAS_FORCE, FORCE, |p| p.force, |p, v| p.force = Some(v)),
    (HAS_ALTITUDE, ANGLE, |p| p.altitude, |p, v| p.altitude = Some(v)),
    (HAS_AZIMUTH, ANGLE, |p| p.azimuth, |p, v| p.azimuth = Some(v)),
];

pub fn encode(points: &[Point]) -> String {
    let times: Vec<i64> = points.iter().map(|p| i64::from(p.ms)).collect();
    let span = times.last().copied().unwrap_or(0);
    let is_even = (0..times.len()).all(|i| (times[i] - even(i, times.len(), span)).abs() <= SLACK);
    let mut flags = if is_even { EVEN } else { 0 };
    for (bit, _, get, _) in OPTIONAL {
        if points.iter().any(|p| get(p).is_some()) {
            flags |= bit;
        }
    }
    let mut out = vec![VERSION, flags];
    put(&mut out, points.len() as u64);
    let xs: Vec<i64> = points.iter().map(|p| steps(p.x, PLACE)).collect();
    let ys: Vec<i64> = points.iter().map(|p| steps(p.y, PLACE)).collect();
    for series in [xs, ys] {
        difference(&difference(&series)).into_iter().for_each(|v| put(&mut out, zigzag(v)));
    }
    if is_even {
        put(&mut out, zigzag(span));
    } else {
        put_sparse(&mut out, &difference(&difference(&times)));
    }
    for (bit, scale, get, _) in OPTIONAL {
        if flags & bit != 0 {
            // 一笔里偶尔缺一个值时记成 -1，正常值都不会是负的。
            let series: Vec<i64> = points.iter().map(|p| get(p).map_or(-1, |v| steps(v, scale).max(0))).collect();
            put_sparse(&mut out, &difference(&series));
        }
    }
    STANDARD_NO_PAD.encode(out)
}

pub fn decode(text: &str) -> Result<Vec<Point>> {
    let bytes = STANDARD_NO_PAD.decode(text.trim_end_matches('=')).map_err(|_| broken())?;
    let [version, flags, rest @ ..] = &bytes[..] else { return Err(broken()) };
    if *version != VERSION {
        return Err(Error::unsupported("笔迹是更新版本的应用写的，请先升级"));
    }
    let mut rest = rest;
    let count = usize::try_from(take(&mut rest)?).unwrap_or(usize::MAX);
    // 每个点的坐标至少两个字节，数目对不上就不用往下读了。
    if count > MOST_POINTS || count.saturating_mul(2) > rest.len() {
        return Err(broken());
    }
    let mut place = || -> Result<Vec<i64>> {
        let series = (0..count).map(|_| take(&mut rest).map(unzigzag)).collect::<Result<Vec<_>>>()?;
        total(&total(&series)?)
    };
    let (xs, ys) = (place()?, place()?);
    let times = if flags & EVEN != 0 {
        let span = unzigzag(take(&mut rest)?);
        (0..count).map(|i| even(i, count, span)).collect()
    } else {
        total(&total(&take_sparse(&mut rest, count)?)?)?
    };
    let mut points = Vec::with_capacity(count);
    for ((x, y), ms) in xs.into_iter().zip(ys).zip(times) {
        let ms = u32::try_from(ms).map_err(|_| broken())?;
        points.push(Point::at(x as f32 / PLACE, y as f32 / PLACE, ms));
    }
    for (bit, scale, _, set) in OPTIONAL {
        if flags & bit != 0 {
            let series = total(&take_sparse(&mut rest, count)?)?;
            for (point, value) in points.iter_mut().zip(series).filter(|(_, value)| *value >= 0) {
                set(point, value as f32 / scale);
            }
        }
    }
    if rest.is_empty() { Ok(points) } else { Err(broken()) }
}

/// 总共走了 `span` 毫秒、间隔均匀时，第 `i` 个点在什么时候。
fn even(i: usize, count: usize, span: i64) -> i64 {
    let last = i64::try_from(count.saturating_sub(1)).unwrap_or(0).max(1);
    let i = i64::try_from(i).unwrap_or(0);
    i.checked_mul(span).map_or(0, |v| (v + last / 2).div_euclid(last))
}

fn difference(series: &[i64]) -> Vec<i64> {
    let mut last = 0;
    series.iter().map(|&v| v - std::mem::replace(&mut last, v)).collect()
}

fn total(series: &[i64]) -> Result<Vec<i64>> {
    let mut sum = 0i64;
    let add = |&v: &i64| {
        sum = sum.checked_add(v).ok_or_else(broken)?;
        Ok(sum)
    };
    series.iter().map(add).collect()
}

/// 多数是零的一串：零只记有几个。
fn put_sparse(out: &mut Vec<u8>, series: &[i64]) {
    let mut at = 0;
    while at < series.len() {
        let zeros = series[at..].iter().take_while(|v| **v == 0).count();
        if zeros > 0 {
            out.push(0);
            put(out, zeros as u64 - 1);
            at += zeros;
        } else {
            put(out, zigzag(series[at]));
            at += 1;
        }
    }
}

fn take_sparse(from: &mut &[u8], count: usize) -> Result<Vec<i64>> {
    let mut out = Vec::with_capacity(count);
    while out.len() < count {
        match take(from)? {
            0 => {
                let zeros = usize::try_from(take(from)?).ok().and_then(|n| n.checked_add(1));
                let zeros = zeros.filter(|n| *n <= count - out.len()).ok_or_else(broken)?;
                out.resize(out.len() + zeros, 0);
            }
            value => out.push(unzigzag(value)),
        }
    }
    Ok(out)
}

fn steps(value: f32, scale: f32) -> i64 {
    // 浮点转整数会自动截到边界，NaN 变成 0，不会出错。
    (f64::from(value) * f64::from(scale)).round() as i64
}

fn zigzag(v: i64) -> u64 {
    ((v << 1) ^ (v >> 63)).cast_unsigned()
}

fn unzigzag(v: u64) -> i64 {
    (v >> 1).cast_signed() ^ -(v & 1).cast_signed()
}

fn put(out: &mut Vec<u8>, mut value: u64) {
    while value >= 0x80 {
        out.push((value & 0x7f) as u8 | 0x80);
        value >>= 7;
    }
    out.push(value as u8);
}

fn take(from: &mut &[u8]) -> Result<u64> {
    let mut value = 0u64;
    for shift in (0..64).step_by(7) {
        let [byte, rest @ ..] = *from else { return Err(broken()) };
        *from = rest;
        value |= u64::from(byte & 0x7f) << shift;
        if byte & 0x80 == 0 {
            return Ok(value);
        }
    }
    Err(broken())
}

fn broken() -> Error {
    Error::corrupt("有一笔的数据读不出来")
}
