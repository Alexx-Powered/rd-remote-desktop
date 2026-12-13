/* A normal Linux x86-64 executable with an embedded isolated Python zipapp. */
#include <unistd.h>
#include <stdio.h>
#include <stdlib.h>
#include <limits.h>
int main(int argc, char **argv) {
    char path[PATH_MAX]; ssize_t n=readlink("/proc/self/exe",path,sizeof(path)-1);
    if(n<1||(size_t)n>=sizeof(path)-1) return 125;
    path[n]='\0';
    char **args=calloc((size_t)argc+7,sizeof(*args));
    if(!args) return 125;
    args[0]="/usr/bin/python3"; args[1]="-I"; args[2]="-B"; args[3]="-u"; args[4]=path;
    for(int i=1;i<argc;i++)args[4+i]=argv[i];
    execv(args[0],args); perror("python3"); return 126;
}
