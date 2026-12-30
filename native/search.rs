//! Borrowed UTF-16 buffers. No pointers retained across a call. Non-ASCII
//! text travels through the original .NET Unicode implementation.
use std::slice;

#[no_mangle]
pub extern "C" fn ld_abi() -> u32 { 1 }

#[inline(always)]
fn fold(c: u16) -> u16 {
    if (65..=90).contains(&c) { c + 32 } else { c }
}
#[inline(always)]
fn word(c: u16) -> bool { (97..=122).contains(&c) || (48..=57).contains(&c) }

fn words(text: &[u16], lower: &mut [u16], spans: &mut [u32]) -> i32 {
    let (mut start, mut n) = (0, 0);
    for (i, &ch) in text.iter().enumerate() {
        if ch > 127 { return -1; }
        let c = fold(ch);
        lower[i] = c;
        if !word(c) {
            if i - start >= 2 {
                spans[n] = ((start as u32) << 16) | (i-start) as u32;
                n += 1;
            }
            start = i+1;
        }
    }
    if text.len() - start >= 2 {
        spans[n] = ((start as u32) << 16) | (text.len()-start) as u32;
        n += 1;
    }
    n as i32
}

/// # Safety
/// Caller pins three non-overlapping arrays of the supplied lengths.
/// Lower and spans are writable, each at least len elements long.
#[no_mangle]
pub unsafe extern "C" fn ld_words(src:*const u16, len:i32, lower:*mut u16, spans:*mut u32, capacity:i32) -> i32 {
    if len==0 { return 0; }
    if src.is_null() || lower.is_null() || spans.is_null() || !(1..=4096).contains(&len) || capacity<len {return -1;}
    let n=len as usize;
    unsafe { words(slice::from_raw_parts(src,n),slice::from_raw_parts_mut(lower,n),slice::from_raw_parts_mut(spans,n)) }
}

// Lowercase ASCII query terms, separated by a single space.
// Document search counts whole words only, project search counts substrings.
fn matches(text:&[u16], query:&[u16], whole:bool, mut seen:u64) -> Option<u64> {
    let mut terms:[&[u16];64]=[&[];64];
    let mut initials=[0u64;128];
    for (k,t) in query.split(|&v| v==32).enumerate() {
        if k>=64 || t.is_empty() || t[0]>=128 {return None;}
        terms[k]=t;
        let bit=1u64<<k;
        if seen & bit==0 {initials[t[0] as usize]|=bit;}
    }
    if text.iter().any(|&v| v>127) {return None;}
    for (i,&v) in text.iter().enumerate(){
        let c=fold(v) as usize;
        let mut candidates=initials[c];
        if candidates==0 || (whole && i>0 && word(fold(text[i-1]))) { continue; }
        while candidates!=0 {
            let k=candidates.trailing_zeros() as usize;
            let bit=1u64<<k;
            candidates&=candidates-1;
            let term=terms[k];
            let end=i+term.len();
            if end>text.len() || (whole && end<text.len() && word(fold(text[end]))) {continue;}
            if text[i+1..end].iter().zip(&term[1..]).all(|(&x,&y)|fold(x)==y) {
                seen|=bit;
                initials[c]&=!bit;
            }
        }
    }
    Some(seen)
}

/// # Safety
/// The three string arguments are pinned, readable UTF-16 for this call.
/// A zero length prefix or body may use a null pointer.
#[no_mangle]
pub unsafe extern "C" fn ld_count(text:*const u16,n:i32,file:*const u16,f:i32,q:*const u16,m:i32,whole:i32)->i32{
    if !(0..=65536).contains(&n) || !(0..=4096).contains(&f) || !(1..=4096).contains(&m)
        || q.is_null() || (n>0 && text.is_null()) || (f>0 && file.is_null()) {return -1;}
    let query=unsafe {slice::from_raw_parts(q,m as usize)};
    let mut seen=0;
    for (p,size) in [(file,f),(text,n)] {
        if size==0 {continue;}
        let data=unsafe {slice::from_raw_parts(p,size as usize)};
        match matches(data,query,whole!=0,seen) {
            Some(val)=>seen=val,
            None=>return -1,
        }
    }
    seen.count_ones() as i32
}
#[cfg(test)]
mod tests {
    use super::*;
    fn u(s:&str)->Vec<u16>{s.encode_utf16().collect()}
    #[test] fn positions(){
        let mut lower=[0;32];let mut spans=[0;32];
        assert_eq!(words(&u("X_A1  beta"),&mut lower,&mut spans),2);
        assert_eq!(&lower[..10],u("x_a1  beta"));
        assert_eq!(&spans[..2],&[(2<<16)|2,(6<<16)|4]);
        assert_eq!(words(&u("Aé"),&mut lower,&mut spans),-1);
    }
    #[test] fn semantics(){
        for whole in [true,false] {
            assert_eq!(matches(&u("Alpha_bEtA alpha"),&u("alpha beta"),whole,0),Some(3));
        }
        assert_eq!(matches(&u("abcde"),&u("abc cd de"),true,0),Some(0));
        assert_eq!(matches(&u("abcde"),&u("abc cd de"),false,0),Some(7));
        assert_eq!(matches(&u("naïve"),&u("na"),true,0),None);
        assert_eq!(matches(&u("A..b"),&u("a b"),true,1),Some(3));
    }
    #[test] fn guards(){
        let q=u(&vec!["abc";64].join(" "));
        assert_eq!(matches(&u("ABC"),&q,true,0),Some(u64::MAX));
        assert_eq!(matches(&u("abc"),&u(&vec!["abc";65].join(" ")),true,0),None);
        assert_eq!(unsafe {ld_words(std::ptr::null(),5,std::ptr::null_mut(),std::ptr::null_mut(),1)},-1);
        assert_eq!(unsafe {ld_count(std::ptr::null(),-1,std::ptr::null(),0,std::ptr::null(),2,0)},-1);
    }
}
