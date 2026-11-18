cmake_minimum_required(VERSION 3.16)
project(g4-bridge VERSION 0.1.0 LANGUAGES CXX)

# Geant4 with GDML: the geometry comes as the GDML file ROOT wrote for the geometry as it stands in
# Unity, so a Geant4 built without GDML cannot be used — and CMake says so here, not at run time.
find_package(Geant4 REQUIRED gdml)
include(${Geant4_USE_FILE})

add_executable(g4-bridge src/main.cpp)
target_link_libraries(g4-bridge PRIVATE ${Geant4_LIBRARIES})
target_compile_definitions(g4-bridge PRIVATE G4B_VERSION="${PROJECT_VERSION}" G4B_PROTOCOL_VERSION=1)

# Found again when launched from an editor that inherited no environment: the library directory of
# the Geant4 it was built against is written into it.
get_target_property(_g4_location Geant4::G4run LOCATION)
get_filename_component(_g4_libdir "${_g4_location}" DIRECTORY)
set_target_properties(g4-bridge PROPERTIES
  BUILD_RPATH "${_g4_libdir}"
  INSTALL_RPATH "${_g4_libdir}"
  INSTALL_RPATH_USE_LINK_PATH TRUE)

install(TARGETS g4-bridge RUNTIME DESTINATION bin)
