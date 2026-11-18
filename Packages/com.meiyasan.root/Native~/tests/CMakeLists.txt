# Tessellation is tested against solids whose volume is known in closed form, built in code so the
# tests need no data files and no particular ROOT version.
add_executable(mesh_tests mesh_tests.cpp ../src/Mesh.cpp)
target_include_directories(mesh_tests PRIVATE ../src)
target_link_libraries(mesh_tests PRIVATE ROOT::Core ROOT::Geom ${RB_OPTIONAL_TARGETS})
target_compile_definitions(mesh_tests PRIVATE RB_HAS_CSG=${RB_HAS_CSG})
set_target_properties(mesh_tests PROPERTIES BUILD_RPATH "${_root_libdir}")
add_test(NAME mesh_tests COMMAND mesh_tests)

# The bridge's own contract: every command answers with one JSON document that says ok:true.
add_test(NAME capabilities COMMAND root-bridge capabilities)
set_tests_properties(capabilities PROPERTIES PASS_REGULAR_EXPRESSION "\"ok\":true")
add_test(NAME unknown_command COMMAND root-bridge nonsense)
set_tests_properties(unknown_command PROPERTIES WILL_FAIL TRUE)
