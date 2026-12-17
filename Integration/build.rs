fn main() {
    println!("cargo:rerun-if-changed=dokan.cpp");
    println!("cargo:rerun-if-changed=../work/dokan/");
    cc::Build::new()
        .cpp(true)
        .file("dokan.cpp")
        .include("../work/dokan")
        .std("c++17")
        .define("UNICODE", None)
        .define("_UNICODE", None)
        .define("VS_TESTS", None)
        .compile("vinyl_dokan");
}
