"""Classify the entire PR. Never infer scope from a title, label or branch name."""
import json
import os
import re
import subprocess

APP = 'desktop/original-web-workbench/'
HOST = APP + 'src/Host/'


def classify(paths):
    groups = set()
    for path in paths:
        if path == 'README.md' or (re.fullmatch(r'docs/.+\.md', path) and path != 'docs/install-preview.md'):
            continue
        if path in {HOST + name for name in (
                'ReadingWidget.js', 'ReadingWidgetWindow.cs', 'ReadingRoom.js', 'ReadingRoomWindow.cs',
                'ReadingShared.js', 'ReadingPage.cs', 'OriginalUiWindow.Reading.cs')}:
            groups.add('reading')
        elif path in {HOST + 'DesktopWorkbench.css', HOST + 'CaptionControlsTheme.xaml',
                      HOST + 'WorkbenchCaption.xaml', HOST + 'QuickCaptureWindow.xaml'}:
            groups.add('layout')
        elif path in {HOST + 'Recorder/Page/page.css', 'desktop/native-sticky-prototype/Wpf/GlassTodoView.xaml'}:
            groups.add('widget')
        elif re.fullmatch(r'local-ui/frontend/public/(?:glass|mobile|style|review|memos|tokens|workbench)\.css', path):
            groups.add('style')
        else:
            return 'full'
    if not paths or len(groups) > 1:
        return 'full'
    return next(iter(groups), 'docs')


def plan(event, base):
    if event != 'pull_request' or not re.fullmatch('[0-9a-f]{40}', base):
        return 'full'
    try:
        diff = subprocess.check_output(['git', 'diff', '--no-renames', '--name-status', '-z', base, 'HEAD', '--'])
        fields = diff.decode('utf-8').split('\0')[:-1]
    except (subprocess.CalledProcessError, UnicodeError):
        return 'full'
    if len(fields) % 2 or any(kind not in ('M', 'A') for kind in fields[::2]):
        return 'full'
    return classify(fields[1::2])


def verify():
    reader = HOST + 'ReadingWidget.js'
    layout = HOST + 'QuickCaptureWindow.xaml'
    assert classify(['README.md', 'docs/help.md']) == 'docs'
    assert classify([reader, HOST + 'ReadingWidgetWindow.cs']) == 'reading'
    assert classify([layout]) == 'layout'
    assert classify([HOST + 'Recorder/Page/page.css']) == 'widget'
    assert classify(['local-ui/frontend/public/memos.css']) == 'style'
    assert classify([reader, layout]) == 'full'
    assert classify([]) == 'full'
    for critical in ('docs/install-preview.md', 'CHANGELOG.md', APP + 'packaging/Build-ReadOnlyInstaller.ps1',
                     HOST + 'App.xaml.cs', HOST + 'StableUpdate.cs', HOST + 'OriginalUiWindow.Network.cs',
                     HOST + 'OriginalUiWindow.TodoSync.cs', '.github/workflows/desktop-ci.yml', 'unknown'):
        assert classify([reader, critical]) == 'full', critical
    assert plan('schedule', '') == plan('pull_request', '') == 'full'


if __name__ == '__main__':
    verify()
    event = os.environ['GITHUB_EVENT_NAME']
    scope = plan(event, os.environ.get('BASE_SHA', ''))
    # Manual installer handoffs, encrypted evidence and the nightly sweep
    # use the complete original sequence on one Windows machine.
    if event in ('workflow_dispatch', 'schedule') or os.environ.get('SINGLE_RUN') == 'true':
        scope, lanes = 'full', ['all']
    else:
        lanes = ['shell', 'layout']
    with open(os.environ['GITHUB_OUTPUT'], 'a') as output:
        print('scope=' + scope, 'lanes=' + json.dumps(lanes), sep='\n', file=output)
    with open(os.environ['GITHUB_STEP_SUMMARY'], 'a') as summary:
        print('Desktop test scope: **' + scope + '**', file=summary)
