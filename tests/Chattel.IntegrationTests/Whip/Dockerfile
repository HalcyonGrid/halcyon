# Test-only legacy server; source pinned independently of the local sibling checkout.
FROM ubuntu:24.04
ARG DEBIAN_FRONTEND=noninteractive
RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates curl cmake g++ make libsqlite3-dev \
    libboost-dev libboost-system-dev libboost-thread-dev libboost-filesystem-dev libboost-program-options-dev libboost-date-time-dev libboost-regex-dev \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /src
RUN curl -fsSL https://codeload.github.com/HalcyonGrid/whip-server/tar.gz/2b80d01b0029d93a4bfcc2fc2c0900002bedbfb3 \
    | tar xz --strip-components=1
# Replace the retired Conan recipe with distribution-provided build dependencies.
RUN sed -i '/include(conanbuildinfo.cmake)/c\find_package(Boost REQUIRED COMPONENTS system thread filesystem program_options date_time regex)\nset(CONAN_LIBS ${Boost_LIBRARIES} sqlite3)' CMakeLists.txt \
    && sed -i '/conan_basic_setup()/d' CMakeLists.txt \
    && cmake -S . -B build -DCMAKE_BUILD_TYPE=Release \
    && cmake --build build -j2
WORKDIR /server
COPY whip.cfg ./whip.cfg
RUN mkdir assets && cp /src/build/whip ./whip
EXPOSE 32700
ENTRYPOINT ["./whip"]
