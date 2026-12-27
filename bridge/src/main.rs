//! plant-bridge: runs the boiler simulator in real time and serves its 80 readings as Modbus TCP input registers.
//!
//! Register map (input registers, function 04; the same values answer holding reads, function 03):
//!
//! | address | value |
//! |---|---|
//! | 2 i, 2 i + 1 | reading i (0..80) as a float32, high word first |
//! | 160, 161 | simulator clock in seconds, float32, the heartbeat |
//! | 162 | 0 while running, otherwise why the model stopped |
//!
//! Only reads are served. Orders to the plant come from the command line, so nothing on the network can change it.

use std::io::{Read, Write};
use std::net::{TcpListener, TcpStream};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use plant::run::{STEP, advance, begin, order};
use plant::site::{NREAD, Row, SEEN0, SIZE, site_vessel};

const REGISTERS: usize = 163;
const HEARTBEAT: usize = 160;
const STATUS: usize = 162;

struct Options {
    listen: String,
    unit: u8,
    speed: f64,
    seed: f64,
    cold: bool,
    orders: Vec<(f64, u32, f64)>,
}

fn usage() -> ! {
    eprintln!(
        "usage: plant-bridge [--listen 127.0.0.1:5020] [--unit 1] [--speed 1] [--seed 1] [--cold]\n\
         \x20                   [--at SECONDS:ORDER:VALUE]...\n\
         --at gives the plant an order at a simulated time, e.g. --at 30:108:0 stops feed pump 1 after 30 s."
    );
    std::process::exit(2)
}

fn parse() -> Options {
    let mut o = Options { listen: "127.0.0.1:5020".into(), unit: 1, speed: 1.0, seed: 1.0, cold: false, orders: vec![] };
    let mut args = std::env::args().skip(1);
    while let Some(a) = args.next() {
        let mut val = || args.next().unwrap_or_else(|| usage());
        match a.as_str() {
            "--listen" => o.listen = val(),
            "--unit" => o.unit = val().parse().unwrap_or_else(|_| usage()),
            "--speed" => o.speed = val().parse().unwrap_or_else(|_| usage()),
            "--seed" => o.seed = val().parse().unwrap_or_else(|_| usage()),
            "--cold" => o.cold = true,
            "--at" => {
                let v = val();
                let p: Vec<&str> = v.split(':').collect();
                let (Some(t), Some(w), Some(x)) = (
                    p.first().and_then(|s| s.parse().ok()),
                    p.get(1).and_then(|s| s.parse().ok()),
                    p.get(2).and_then(|s| s.parse().ok()),
                ) else {
                    usage()
                };
                o.orders.push((t, w, x));
            }
            _ => usage(),
        }
    }
    if !(o.speed > 0.0 && o.speed <= 100.0) {
        eprintln!("--speed must be above 0 and at most 100");
        std::process::exit(2)
    }
    o.orders.sort_by(|a, b| a.0.total_cmp(&b.0));
    o
}

/// Copies the plant's readings into the register bank as big-endian float32 pairs.
fn publish(s: &Row, seconds: f64, status: u32, bank: &mut [u16; REGISTERS]) {
    let mut put = |at: usize, x: f64| {
        let bits = (x as f32).to_bits();
        bank[at] = (bits >> 16) as u16;
        bank[at + 1] = bits as u16;
    };
    for i in 0..NREAD {
        put(2 * i, s[SEEN0 + i]);
    }
    put(HEARTBEAT, seconds);
    bank[STATUS] = status.min(u16::MAX as u32) as u16;
}

fn simulate(o: &Options, bank: Arc<Mutex<[u16; REGISTERS]>>) {
    let v = site_vessel();
    let mut s: Box<Row> = Box::new([0.0; SIZE]);
    begin(&mut s, !o.cold, o.seed, 7.0, v);
    let mut seconds = 0.0;
    let mut next = 0;
    let mut stopped = 0;
    let start = Instant::now();
    loop {
        // Catch up to wall-clock time times the speed, one 50 ms step at a time.
        let due = start.elapsed().as_secs_f64() * o.speed;
        while stopped == 0 && seconds + STEP <= due {
            while next < o.orders.len() && o.orders[next].0 <= seconds {
                let (_, what, value) = o.orders[next];
                let why = order(&mut s, what, value);
                eprintln!("t={seconds:.0}s order {what}={value} -> {}", if why == 0 { "done".into() } else { format!("refused ({why})") });
                next += 1;
            }
            stopped = advance(&mut s, v);
            seconds += STEP;
            if stopped > 0 {
                eprintln!("t={seconds:.0}s the model stopped (reason {stopped}); the clock stays still");
            }
        }
        publish(&s, seconds, stopped, &mut bank.lock().unwrap());
        thread::sleep(Duration::from_millis(50));
    }
}

/// Answers one request PDU. Exceptions: 1 unknown function, 2 bad address, 3 bad count.
fn answer(pdu: &[u8], bank: &[u16; REGISTERS]) -> Vec<u8> {
    let f = pdu.first().copied().unwrap_or(0);
    let fail = |code: u8| vec![f | 0x80, code];
    if f != 3 && f != 4 {
        return fail(1);
    }
    if pdu.len() != 5 {
        return fail(3);
    }
    let start = u16::from_be_bytes([pdu[1], pdu[2]]) as usize;
    let count = u16::from_be_bytes([pdu[3], pdu[4]]) as usize;
    if count == 0 || count > 125 {
        return fail(3);
    }
    if start + count > REGISTERS {
        return fail(2);
    }
    let mut out = vec![f, (count * 2) as u8];
    for r in &bank[start..start + count] {
        out.extend_from_slice(&r.to_be_bytes());
    }
    out
}

fn serve(mut c: TcpStream, unit: u8, bank: Arc<Mutex<[u16; REGISTERS]>>) -> std::io::Result<()> {
    c.set_nodelay(true)?;
    let mut head = [0u8; 7];
    loop {
        c.read_exact(&mut head)?;
        let len = u16::from_be_bytes([head[4], head[5]]) as usize;
        if head[2] != 0 || head[3] != 0 || !(2..=254).contains(&len) {
            return Ok(()); // not Modbus TCP: hang up
        }
        let mut pdu = vec![0u8; len - 1];
        c.read_exact(&mut pdu)?;
        let reply = if head[6] != unit { vec![pdu.first().copied().unwrap_or(0) | 0x80, 11] } else { answer(&pdu, &bank.lock().unwrap()) };
        let mut frame = Vec::with_capacity(7 + reply.len());
        frame.extend_from_slice(&head[..4]);
        frame.extend_from_slice(&((reply.len() + 1) as u16).to_be_bytes());
        frame.push(head[6]);
        frame.extend_from_slice(&reply);
        c.write_all(&frame)?;
    }
}

fn main() {
    let o = parse();
    let bank = Arc::new(Mutex::new([0u16; REGISTERS]));
    let listener = TcpListener::bind(&o.listen).unwrap_or_else(|e| {
        eprintln!("cannot listen on {}: {e}", o.listen);
        std::process::exit(1)
    });
    eprintln!(
        "plant-bridge: {} plant at {}x speed, Modbus TCP on {} unit {}",
        if o.cold { "cold" } else { "running" },
        o.speed,
        o.listen,
        o.unit
    );
    let (unit, b) = (o.unit, bank.clone());
    thread::spawn(move || {
        for c in listener.incoming().flatten() {
            let b = b.clone();
            thread::spawn(move || {
                let peer = c.peer_addr().map(|a| a.to_string()).unwrap_or_default();
                eprintln!("client {peer} connected");
                let _ = serve(c, unit, b);
                eprintln!("client {peer} left");
            });
        }
    });
    simulate(&o, bank);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_are_answered_with_big_endian_registers() {
        let mut bank = [0u16; REGISTERS];
        bank[4] = 0x1234;
        bank[5] = 0xABCD;
        assert_eq!(answer(&[4, 0, 4, 0, 2], &bank), vec![4, 4, 0x12, 0x34, 0xAB, 0xCD]);
    }

    #[test]
    fn bad_requests_get_modbus_exceptions() {
        let bank = [0u16; REGISTERS];
        assert_eq!(answer(&[6, 0, 0, 0, 1], &bank), vec![0x86, 1]);
        assert_eq!(answer(&[4, 0, 160, 0, 10], &bank), vec![0x84, 2]);
        assert_eq!(answer(&[3, 0, 0, 0, 126], &bank), vec![0x83, 3]);
    }

    #[test]
    fn a_running_plant_publishes_its_readings() {
        let v = site_vessel();
        let mut s: Box<Row> = Box::new([0.0; SIZE]);
        begin(&mut s, true, 1.0, 7.0, v);
        for _ in 0..200 {
            assert_eq!(advance(&mut s, v), 0);
        }
        let mut bank = [0u16; REGISTERS];
        publish(&s, 10.0, 0, &mut bank);
        let p1 = f32::from_bits(((bank[0] as u32) << 16) | bank[1] as u32);
        assert!((1700.0..2100.0).contains(&p1), "main steam pressure {p1}");
        assert_eq!(f32::from_bits(((bank[160] as u32) << 16) | bank[161] as u32), 10.0);
    }
}
