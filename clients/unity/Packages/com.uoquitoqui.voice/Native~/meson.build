project('uoquitoqui-aec', 'cpp',
  version : '1.0',
  meson_version : '>= 0.63',
  default_options : ['cpp_std=c++17', 'buildtype=release', 'default_library=static', 'b_ndebug=true'])

audio_processing = dependency('webrtc-audio-processing-2',
  fallback : ['webrtc-audio-processing', 'audio_processing_dep'],
  default_options : ['gnustl=disabled'])

system = host_machine.system()
defines = ['-DWEBRTC_POSIX']
link_args = []
if system == 'android'
  defines += ['-DWEBRTC_ANDROID', '-DWEBRTC_LINUX']
  # Keep WebRTC and abseil private to the library, and support 16 KB memory pages.
  link_args += ['-Wl,--exclude-libs,ALL', '-Wl,--gc-sections', '-Wl,-z,max-page-size=16384', '-static-libstdc++']
elif system == 'darwin'
  defines += ['-DWEBRTC_MAC']
  link_args += ['-Wl,-exported_symbols_list,' + meson.current_source_dir() / 'exports.txt', '-Wl,-dead_strip']
endif

# iOS links statically: build.sh merges this archive with its dependencies.
if get_option('static_plugin')
  static_library('uoquitoqui_aec_wrapper', 'echo_canceller.cpp',
    cpp_args : defines + ['-DWEBRTC_IOS'],
    dependencies : audio_processing)
else
  shared_library('uoquitoqui_aec', 'echo_canceller.cpp',
    cpp_args : defines,
    link_args : link_args,
    dependencies : audio_processing)
endif
