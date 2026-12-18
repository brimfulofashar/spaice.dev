#![allow(dead_code)]
//! Shop crate.

use std::fmt;

/// A point.
#[derive(Debug, Clone, Copy)]
pub struct Point {
    pub x: i32,
    y: i32,
}

pub struct Pair(i32, i32);

pub enum Shape {
    Circle { r: f64 },
    Square(f64),
}

pub const ORIGIN: Point = Point { x: 0, y: 0 };
static mut COUNTER: u32 = 0;
type Result<T> = std::result::Result<T, String>;

pub trait Area {
    fn area(&self) -> f64;
    fn describe(&self) -> String {
        format!("area {}", self.area())
    }
}

impl fmt::Display for Point {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "({}, {})", self.x, self.y)
    }
}

impl<T> Holder<T>
where
    T: Iterator<Item = u8>,
{
    pub fn new(inner: T) -> Self {
        Holder { inner }
    }

    pub(crate) async fn first<'a>(&'a mut self) -> Option<&'a u8> {
        let c = '{';
        let raw = r#"a "quoted" } string"#;
        None
    }
}

pub mod geometry {
    pub fn distance(a: &Point, b: &Point) -> f64 {
        0.0
    }
}

mod tests;

macro_rules! square {
    ($x:expr) => { $x * $x };
}

fn main() {
    println!("{}", square!(3));
}
